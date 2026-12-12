using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Les six réglages, chacun « Libre » ou imposé.</summary>
internal sealed class SettingsEditor : TableLayoutPanel
{
    private readonly ComboBox _offDomain, _offline, _days, _paranoid, _update, _autoStart, _personal, _folderIcon, _shareRedirect, _postQuantum, _moveControl;
    private readonly ComboBox? _sharedAccount;

    /// <param name="managerOnly">
    /// Fenêtre d'un responsable de service (0.17.0) : seulement les réglages qu'il peut imposer à ses membres (hors ligne, durée,
    /// mode parano, dossier personnel, démarrage automatique) ; les autres restent « Libre ».
    /// </param>
    public SettingsEditor(bool forException, bool managerOnly = false)
    {
        ColumnCount = 2; AutoSize = true;
        var free = managerOnly ? T("Libre", "Free") : forException ? T("Comme le parc", "As the fleet") : T("Libre", "Free");
        _offDomain = Box(free, T("Autorisées", "Allowed"), T("Interdites", "Forbidden"));
        _offline = Box(free, T("Autorisé", "Allowed"), T("Interdit", "Forbidden"));
        _days = Box(free, T("7 jours", "7 days"), T("14 jours", "14 days"), T("30 jours", "30 days"));
        _paranoid = Box(free, T("Imposé", "Enforced"), T("Interdit", "Forbidden"));
        _update = Box(free, T("Oui", "Yes"), T("Non", "No"));
        _autoStart = Box(free, T("Oui", "Yes"), T("Non", "No"));
        _personal = Box(free, T("Autorisé", "Allowed"), T("Interdit", "Forbidden"));
        _folderIcon = Box(free, FolderIcon.Variants.Select(v => v.Name).ToArray());
        _folderIcon.Width = 320;
        _shareRedirect = Box(free, T("Oui", "Yes"), T("Non", "No"));
        _postQuantum = Box(free, T("Oui", "Yes"), T("Non", "No"));
        _moveControl = Box(free, T("Propriétaire seul", "Owner only"), T("Administrateurs", "Administrators"));
        if (managerOnly)
        {
            Row(T("Disponible hors ligne :", "Available offline:"), _offline);
            Row(T("Durée hors ligne maximale :", "Maximum offline duration:"), _days);
            Row(T("Mode parano :", "Paranoid mode:"), _paranoid);
            Row(T("Démarrage à l'ouverture de session :", "Start at sign-in:"), _autoStart);
            Row(T("Dossier personnel :", "Personal folder:"), _personal);
            return;
        }
        Row(T("Personnes sans domaine :", "People without a domain:"), _offDomain);
        Row(T("Disponible hors ligne :", "Available offline:"), _offline);
        Row(T("Durée hors ligne maximale :", "Maximum offline duration:"), _days);
        Row(T("Mode parano :", "Paranoid mode:"), _paranoid);
        Row(T("Mises à jour automatiques :", "Automatic updates:"), _update);
        Row(T("Démarrage à l'ouverture de session :", "Start at sign-in:"), _autoStart);
        Row(T("Dossier personnel :", "Personal folder:"), _personal);
        Row(T("Icône des dossiers :", "Folder icon:"), _folderIcon);
        Row(T("Dossier du partage transparent :", "Transparent share folder:"), _shareRedirect);
        Row(T("Protection post-quantique :", "Post-quantum protection:"), _postQuantum);
        new ToolTip().SetToolTip(_postQuantum, T(
            "Oui : chaque compte du domaine reçoit une clé post-quantique (code papier à garder) et les nouvelles clés sont hybrides.\n" +
            "Les agents de version antérieure à 0.31.0 refusent ces réglages : mettez-les à jour avant.",
            "Yes: every domain account gets a post-quantum key (paper code to keep) and new keys are hybrid.\n" +
            "Agents older than 0.31.0 refuse these settings: update them first."));
        Row(T("Renommer ou déplacer un dossier :", "Rename or move a folder:"), _moveControl);
        new ToolTip().SetToolTip(_moveControl, T(
            "Imposé : l'agent du propriétaire de chaque dossier inscrit cette règle dans le dossier, avec son emplacement actuel.\n" +
            "Un déplacement fait sans Algosafe n'est alors plus suivi par les postes. Les agents antérieurs à 0.39.0 refusent ces réglages.",
            "Enforced: the agent of each folder's owner writes this rule into the folder, with its current location.\n" +
            "A move made without Algosafe is then no longer followed by the PCs. Agents older than 0.39.0 refuse these settings."));
        if (forException)
        {
            // Seulement dans une exception : « compte partagé » désigne des comptes précis (sessions communes des postes de soins).
            _sharedAccount = Box(T("Non", "No"), T("Oui (dossier personnel interdit)", "Yes (personal folder forbidden)"));
            Row(T("Compte partagé :", "Shared account:"), _sharedAccount);
        }
    }

    private static ComboBox Box(string free, params string[] choices)
    {
        var b = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        b.Items.Add(free);
        b.Items.AddRange(choices);
        b.SelectedIndex = 0;
        return b;
    }

    private void Row(string label, Control c)
    {
        Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
        Controls.Add(c);
    }

    private static bool? Bool(ComboBox b) => b.SelectedIndex switch { 1 => true, 2 => false, _ => null };
    private static int Index(bool? v) => v switch { true => 1, false => 2, null => 0 };

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public FleetSettings Value
    {
        get => new(Bool(_offDomain), Bool(_offline), _days.SelectedIndex switch { 1 => 7, 2 => 14, 3 => 30, _ => null },
                   Bool(_paranoid), Bool(_update))
        {
            AutoStart = Bool(_autoStart), PersonalFolders = Bool(_personal),
            FolderIcon = _folderIcon.SelectedIndex > 0 ? FolderIcon.Variants[_folderIcon.SelectedIndex - 1].Id : null,
            ShareRedirect = Bool(_shareRedirect),
            PostQuantum = Bool(_postQuantum),
            FolderMoveControl = _moveControl.SelectedIndex switch { 1 => Core.Keys.FolderKeys.MoveByOwner, 2 => Core.Keys.FolderKeys.MoveByAdmins, _ => null },
            SharedAccount = _sharedAccount?.SelectedIndex == 1 ? true : null,
        };
        set
        {
            _offDomain.SelectedIndex = Index(value.OffDomain);
            _offline.SelectedIndex = Index(value.OfflineAllowed);
            _days.SelectedIndex = value.MaxOfflineDays switch { 7 => 1, 14 => 2, 30 => 3, _ => 0 };
            _paranoid.SelectedIndex = Index(value.Paranoid);
            _update.SelectedIndex = Index(value.AutoUpdate);
            _autoStart.SelectedIndex = Index(value.AutoStart);
            _personal.SelectedIndex = Index(value.PersonalFolders);
            _folderIcon.SelectedIndex = value.FolderIcon is { } fi ? FolderIcon.Variants.ToList().FindIndex(v => v.Id == fi) + 1 : 0;
            _shareRedirect.SelectedIndex = Index(value.ShareRedirect);
            _postQuantum.SelectedIndex = Index(value.PostQuantum);
            _moveControl.SelectedIndex = value.FolderMoveControl switch { Core.Keys.FolderKeys.MoveByOwner => 1, Core.Keys.FolderKeys.MoveByAdmins => 2, _ => 0 };
            if (_sharedAccount is not null) _sharedAccount.SelectedIndex = value.SharedAccount == true ? 1 : 0;
        }
    }
}
