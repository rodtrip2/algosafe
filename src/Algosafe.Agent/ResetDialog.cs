using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// « Réinitialiser les réglages… » (0.21.0) : repartir de zéro dans la configuration. Ce poste oublie toujours la liste des
/// services, le parc et leurs empreintes ; au choix, la liste et le parc du partage sont mis de côté (renommés, datés, pas
/// effacés, et seulement par leur responsable ou installateur), et la clé de signature de la personne est effacée (sans retour).
/// </summary>
internal sealed class ResetDialog : SimpleDialog
{
    public const string Confirmation = "REINITIALISER";
    private readonly CheckBox _list, _fleet, _key;
    private readonly TextBox _typed = new() { Width = 200, CharacterCasing = CharacterCasing.Upper };

    /// <param name="listPath">Liste des services de ce poste (null : aucune) ; <paramref name="canList"/> : vous en êtes responsable.</param>
    /// <param name="fleetPath">Réglages du parc suivis (null : aucun) ; <paramref name="canFleet"/> : vous en êtes installateur.</param>
    /// <param name="folders">Dossiers reliés à ce poste (ils restent reliés).</param>
    public ResetDialog(string? listPath, bool canList, string? fleetPath, bool canFleet, int folders)
        : base(T("Réinitialiser les réglages", "Reset the settings"), T("Réinitialiser", "Reset"))
    {
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = T(
            "Ce poste oubliera la liste des services, les réglages du parc et leurs empreintes : il faudra les recréer, ou saisir de nouveau leur empreinte. " +
            "Ses mémoires sont rangées dans un dossier daté, pas effacées. Les dossiers chiffrés restent reliés" + (folders > 0 ? $" ({folders})" : "") + ".",
            "This PC will forget the department list, the fleet settings and their fingerprints: you will have to create them again, or enter their fingerprint again. " +
            "Its memory is stored in a dated folder, not erased. Encrypted folders stay linked" + (folders > 0 ? $" ({folders})" : "") + ".") });

        _list = Option(listPath is null
                ? T("Mettre de côté la liste des services du partage (aucune liste trouvée)", "Set aside the share's department list (no list found)")
                : T($"Mettre de côté la liste des services du partage ({listPath})", $"Set aside the share's department list ({listPath})"),
            listPath is not null && canList,
            listPath is null ? null : canList ? T("Tous les postes la perdent : services, pôles et rôles sont à recréer. Elle est renommée « …mis-de-cote-date », pas effacée.",
                                                  "Every PC loses it: departments, poles and roles must be created again. It is renamed \"…mis-de-cote-date\", not erased.")
                                               : T("Réservé au responsable des services.", "Reserved for the departments manager."));
        _fleet = Option(fleetPath is null
                ? T("Mettre de côté les réglages du parc (aucun suivi)", "Set aside the fleet settings (none followed)")
                : T($"Mettre de côté les réglages du parc ({fleetPath})", $"Set aside the fleet settings ({fleetPath})"),
            fleetPath is not null && canFleet,
            fleetPath is null ? null : canFleet ? T("Tous les postes cessent de les suivre ; un nouveau parc aura une nouvelle empreinte. Renommés, pas effacés.",
                                                    "Every PC stops following them; a new fleet will have a new fingerprint. Renamed, not erased.")
                                                 : T("Réservé à un installateur du parc.", "Reserved for a fleet installer."));
        _key = Option(T("Effacer aussi ma clé de signature (fiche de l'annuaire et copies de ce poste)", "Also erase my signing key (directory record and this PC's copies)"), true,
            T("SANS RETOUR. Une nouvelle clé sera créée : les rôles et l'administration des dossiers signés avec l'ancienne ne seront plus possibles par vous " +
              "(un autre administrateur devra vous rajouter, avec votre nouvelle empreinte). Sur un poste hors domaine, votre identité Algosafe est effacée aussi : " +
              "vos dossiers ne s'ouvriront plus que si quelqu'un vous y rajoute.",
              "NO WAY BACK. A new key will be created: roles and folder administration signed with the old one will no longer be possible for you " +
              "(another administrator will have to add you again, with your new fingerprint). On a PC outside a domain, your Algosafe identity is erased too: " +
              "your folders will only open again if someone adds you back."), danger: true);
        _key.Checked = true;
        AddRow(T($"Tapez {Confirmation} :", $"Type {Confirmation}:"), _typed);
    }

    private CheckBox Option(string text, bool enabled, string? help, bool danger = false)
    {
        var box = new CheckBox { AutoSize = true, MaximumSize = new Size(560, 0), Text = text, Enabled = enabled, Checked = enabled };
        AddFull(box);
        if (help is not null)
            AddFull(new Label { AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(20, 0, 0, 8), ForeColor = danger ? Theme.Danger : Theme.Muted, Text = help });
        return box;
    }

    public bool SetAsideList => _list.Enabled && _list.Checked;
    public bool SetAsideFleet => _fleet.Enabled && _fleet.Checked;
    public bool EraseKey => _key.Checked;

    protected override bool Accept()
    {
        if (_typed.Text.Trim() != Confirmation) throw new ArgumentException(T($"Tapez {Confirmation} pour confirmer.", $"Type {Confirmation} to confirm."));
        return true;
    }
}
