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
        // Emplacement signé (0.39.0) : seul un chemin vers le même emplacement (autre serveur, nom ou adresse) est libre ;
        // un vrai déplacement est confirmé par une personne autorisée, et refusé aux autres.
        bool confirm = false;
        if (a.Current?.Location is { } signed && Places.KeyOf(path) is { } key && !Core.Sync.FolderLocation.Same(key, signed))
        {
            if (!a.CanMove)
            {
                MessageBox.Show(T($"« {a.Name} » a un emplacement fixé ({signed}) et vous n'êtes pas autorisé à le déplacer : Algosafe ne le synchronisera pas à ce nouvel emplacement.\n\n{MoversText(a)}",
                                  $"\"{a.Name}\" has a fixed location ({signed}) and you are not allowed to move it: Algosafe will not sync it at this new location.\n\n{MoversText(a)}"),
                    "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(T($"Ce n'est pas l'emplacement fixé de « {a.Name} » ({signed}).\n\nConfirmer ce nouvel emplacement pour tous les membres ?",
                                  $"This is not the fixed location of \"{a.Name}\" ({signed}).\n\nConfirm this new location for all members?"),
                    "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            confirm = true;
        }
        else if (a.Current is null) confirm = true; // dossier pas ouvert : choix fait ici, confirmé à la réouverture si autorisé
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

        var movedId = a.Link.FolderId;
        Relocate(a, new FolderAgent.Relocation(path, false, a.Link.LocalName, a.Link.LastName ?? Path.GetFileName(path.TrimEnd('\\', '/'))));
        if (confirm)
            lock (_agents) foreach (var n in _agents.Where(x => x.Link.FolderId == movedId)) n.ConfirmPlaceOnNextRun = true;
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

/// <summary>Qui peut renommer ou déplacer un dossier, déplacer, confirmer un emplacement (0.39.0).</summary>
internal sealed partial class TrayApp
{
    /// <summary>Qui peut renommer ou déplacer ce dossier, en clair.</summary>
    internal static string MoversText(FolderAgent a)
    {
        var r = a.Current;
        if (r is null) return "";
        var rule = FolderAgent.FleetMoveControl is { } fleet && !FolderKeys.AtLeastAsStrict(FolderKeys.MoveControlOf(r), fleet) ? fleet : FolderKeys.MoveControlOf(r);
        var who = rule switch
        {
            FolderKeys.MoveByOwner => new List<string> { r.Owner.Sid },
            FolderKeys.MoveByDesignated => r.Members.Where(m => m.Role.IsAdmin() || r.Movers?.Contains(m.Sid) == true).Select(m => m.Sid).ToList(),
            _ => r.Members.Where(m => m.Role.IsAdmin()).Select(m => m.Sid).ToList(),
        };
        return T("Peuvent le renommer ou le déplacer : ", "Can rename or move it: ") + string.Join(", ", who.Select(People.Name)) + ".";
    }

    internal static void NotAllowedToMove(FolderAgent a) =>
        MessageBox.Show(T($"Vous n'êtes pas autorisé à renommer ou déplacer « {a.FolderName} ».\n\n{MoversText(a)}",
                          $"You are not allowed to rename or move \"{a.FolderName}\".\n\n{MoversText(a)}"),
            "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);

    /// <summary>« Déplacer le dossier… » : choisir le nouveau dossier parent, sur le même partage.</summary>
    internal void MoveFolder(FolderAgent a)
    {
        if (!a.IsOpen)
        {
            MessageBox.Show(T($"« {a.Name} » ne peut pas être déplacé pour l'instant : le partage est injoignable.", $"\"{a.Name}\" cannot be moved right now: the share is unreachable."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!a.CanMove) { NotAllowedToMove(a); return; }
        using var pick = new FolderBrowserDialog
        {
            Description = T($"Où déplacer « {a.FolderName} » ? Choisissez le dossier qui le contiendra, sur le même partage.", $"Where to move \"{a.FolderName}\"? Choose the folder that will contain it, on the same share."),
            UseDescriptionForTitle = true, ShowNewFolderButton = true,
            InitialDirectory = Path.GetDirectoryName(a.Link.SharePath.TrimEnd('\\', '/')) ?? "",
        };
        if (pick.ShowDialog() != DialogResult.OK) return;
        try
        {
            WorkProgressForm.Wait(null, T($"Déplacement de « {a.FolderName} »", $"Moving \"{a.FolderName}\""), () => a.MoveTo(pick.SelectedPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or InvalidDataException)
        {
            _log($"[{a.Name}] Déplacement refusé : {ex.Message}");
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Confirmer l'emplacement actuel d'un dossier déplacé sans Algosafe (personne autorisée).</summary>
    internal void ConfirmPlace(FolderAgent a)
    {
        if (MessageBox.Show(T($"« {a.Name} » a été déplacé sans passer par Algosafe ({a.PlaceHere}, au lieu de {a.Current?.Location}).\n\nConfirmer ce nouvel emplacement pour tous les membres ?",
                              $"\"{a.Name}\" was moved without going through Algosafe ({a.PlaceHere}, instead of {a.Current?.Location}).\n\nConfirm this new location for all members?"),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try { a.ConfirmPlace(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or InvalidDataException)
        {
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Refresh();
    }

    /// <summary>« Qui peut renommer ou déplacer… » (propriétaire).</summary>
    internal void ChooseMovers(FolderAgent a)
    {
        if (!a.IsOwner || a.Current is null) return;
        using var dlg = new MoveControlDialog(a);
        if (dlg.ShowDialog() == DialogResult.OK) Refresh();
    }
}

/// <summary>Règle choisie par le propriétaire : propriétaire seul, administrateurs, ou administrateurs et membres désignés.</summary>
internal sealed class MoveControlDialog : SimpleDialog
{
    private readonly FolderAgent _agent;
    private readonly RadioButton _owner = new() { Text = T("Le propriétaire seul", "The owner only"), AutoSize = true };
    private readonly RadioButton _admins = new() { Text = T("Les administrateurs (propriétaire et co-administrateurs)", "The administrators (owner and co-administrators)"), AutoSize = true };
    private readonly RadioButton _designated = new() { Text = T("Les administrateurs et les membres cochés :", "The administrators and the ticked members:"), AutoSize = true };
    private readonly CheckedListBox _members = new() { Width = 420, Height = 140, CheckOnClick = true };
    private readonly List<string> _sids = [];

    public MoveControlDialog(FolderAgent agent) : base(T("Qui peut renommer ou déplacer", "Who can rename or move"), T("Enregistrer", "Save"))
    {
        _agent = agent;
        var r = agent.Current!;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T($"« {agent.FolderName} » : qui peut le renommer ou le déplacer ? Le choix est signé dans le journal du dossier, avec son emplacement actuel ({agent.PlaceHere ?? "dossier local, non contrôlé"}) : " +
                     "un déplacement fait sans Algosafe n'est alors plus suivi par les postes, et une personne autorisée le remet en place. Les membres doivent avoir Algosafe 0.39.0 ou plus récent.",
                     $"\"{agent.FolderName}\": who can rename or move it? The choice is signed in the folder's journal, with its current location ({agent.PlaceHere ?? "local folder, not controlled"}): " +
                     "a move made without Algosafe is then no longer followed by the PCs, and an allowed person puts it back. Members need Algosafe 0.39.0 or later."),
        });
        AddFull(_owner);
        AddFull(_admins);
        AddFull(_designated);
        foreach (var m in r.Members.Where(m => !m.Role.IsAdmin()))
        {
            _sids.Add(m.Sid);
            _members.Items.Add($"{People.Name(m.Sid)} ({m.Role.ToDisplay()})", r.Movers?.Contains(m.Sid) == true);
        }
        AddFull(_members);
        var rule = FolderKeys.MoveControlOf(r);
        (rule switch { FolderKeys.MoveByOwner => _owner, FolderKeys.MoveByDesignated => _designated, _ => _admins }).Checked = true;
        if (FolderAgent.FleetMoveControl is { } fleet)
        {
            // Règle du parc : les choix moins stricts sont grisés.
            if (fleet == FolderKeys.MoveByOwner) { _admins.Enabled = false; _designated.Enabled = false; _owner.Checked = true; }
            else _designated.Enabled = false;
            if (!_designated.Enabled && _designated.Checked) _admins.Checked = true;
            AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Color.DimGray,
                Text = T("Règle imposée par l'installateur du parc : les choix moins stricts sont grisés.", "Rule enforced by the fleet installer: less strict choices are greyed out.") });
        }
        void Sync() => _members.Enabled = _designated.Checked;
        _designated.CheckedChanged += (_, _) => Sync();
        Sync();
    }

    protected override bool Accept()
    {
        var control = _owner.Checked ? FolderKeys.MoveByOwner : _designated.Checked ? FolderKeys.MoveByDesignated : FolderKeys.MoveByAdmins;
        var movers = control == FolderKeys.MoveByDesignated ? _members.CheckedIndices.Cast<int>().Select(i => _sids[i]).ToList() : null;
        WorkProgressForm.Wait(this, T("Enregistrement de la règle", "Saving the rule"), () => _agent.SetMoveControl(control, movers));
        Program.Log($"[{_agent.Name}] Qui peut renommer ou déplacer : {control}{(movers is null ? "" : $" (+{movers.Count})")}.");
        return true;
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
        WorkProgressForm.Wait(this, T("Recherche du dossier", "Looking for the folder"), () =>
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
        });
        if (FolderRelocation.SamePath(path, _agent.Link.SharePath))
            throw new InvalidOperationException(T("C'est déjà l'emplacement de ce dossier.", "This is already the folder's location."));
        NewPath = path;
        return true;
    }
}
