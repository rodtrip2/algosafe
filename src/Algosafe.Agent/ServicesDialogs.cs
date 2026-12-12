using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Création de la liste : clé de récupération du futur responsable des services, clé de dernier recours facultative.</summary>
internal sealed class CreateServicesDialog : SimpleDialog
{
    private readonly TextBox _pole = new() { Width = 360 };
    private readonly TextBox _lastResort = new() { Width = 360 };
    private readonly TextBox _organisation = new() { Width = 360, MaxLength = 120 };
    private readonly CheckBox _provisional = new() { AutoSize = true, MaximumSize = new Size(560, 0),
        Text = T("À titre provisoire : je transmettrai ce rôle plus tard à la personne prévue",
                 "Provisionally: I will hand this role over later to the intended person") };
    private readonly string _me;

    public CreateServicesDialog(string me) : base(T("Créer la liste des services", "Create the department list"), T("Créer", "Create"))
    {
        _me = me;
        var intro = new Label { AutoSize = true, MaximumSize = new Size(560, 0) };
        var hint = new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Theme.Muted };
        var keyLabel = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
        var create = new Button { AutoSize = true };
        void ApplyMode()
        {
            bool p = _provisional.Checked;
            intro.Text = p
                ? T($"Vous ({me}) serez responsable des services à titre provisoire, jusqu'à la passation à la personne prévue.",
                    $"You ({me}) will be the departments manager provisionally, until the handover to the intended person.")
                : T($"Vous ({me}) deviendrez responsable des services. Choisissez votre clé publique de récupération (fichier .pub.json) ; si vous n'en avez pas, créez-la ici : le code papier s'affichera une seule fois.",
                    $"You ({me}) will become the departments manager. Choose your recovery public key (.pub.json file); if you have none, create it here: the paper code will be shown only once.");
            hint.Text = p
                ? T("Une clé de récupération est obligatoire, même à titre provisoire : elle récupère les dossiers des services sans pôle. " +
                    "Créez ici la clé provisoire du responsable des services (« Créer la clé provisoire… »), réservée à ce rôle. Vous la détruirez après la passation.\n" +
                    "Votre clé personnelle de responsable de service se crée ensuite, quand vous ajoutez votre service (« Ajouter un service… » > « Créer ma clé… »). Ce sont deux clés différentes.",
                    "A recovery key is required, even provisionally: it recovers the folders of the departments without a pole. " +
                    "Create the departments manager's provisional key here (\"Create the provisional key…\"), reserved for this role. You will destroy it after the handover.\n" +
                    "Your own department manager key is created afterwards, when you add your department (\"Add a department…\" > \"Create my key…\"). They are two different keys.")
                : T("Cochez cette case si une autre personne doit prendre ce rôle plus tard.", "Tick this box if someone else is to take this role later.");
            keyLabel.Text = p ? T("Clé provisoire du responsable des services :", "Departments manager's provisional key:") : T("Ma clé de récupération :", "My recovery key:");
            create.Text = p ? T("Créer la clé provisoire…", "Create the provisional key…") : T("Créer ma clé…", "Create my key…");
        }
        create.Click += (_, _) => { if (RecoveryKeyDialog.Run(this, _provisional.Checked ? T($"{Short(me)} - pôle provisoire", $"{Short(me)} - provisional departments manager") : me) is { } path) _pole.Text = path; };
        _provisional.CheckedChanged += (_, _) => ApplyMode();
        ApplyMode();
        AddRow(T("Nom de l'organisation (facultatif) :", "Organisation name (optional):"), _organisation);
        AddFull(intro);
        AddFull(_provisional);
        AddFull(hint);
        AddRow(keyLabel, _pole, Pair(ServicesForm.BrowsePublic(_pole), create));
        AddRow(T("Clé de dernier recours (facultatif) :", "Last-resort key (optional):"), _lastResort, ServicesForm.BrowsePublic(_lastResort));
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Theme.Muted, Text = T("La clé de dernier recours (direction) ouvre aussi les dossiers personnels. Elle peut être ajoutée plus tard.",
            "The last-resort key (management) also opens personal folders. It can be added later.") });
    }

    public RecoveryPublicKey? PoleRecovery { get; private set; }
    public RecoveryPublicKey? LastResortKey { get; private set; }
    public string? Organisation => _organisation.Text.Trim().Length == 0 ? null : _organisation.Text.Trim();
    public bool Provisional => _provisional.Checked;

    private static string Short(string name) => name.Contains('\\') ? name[(name.LastIndexOf('\\') + 1)..] : name;

    internal static FlowLayoutPanel Pair(params Control[] c)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        p.Controls.AddRange(c);
        return p;
    }

    protected override bool Accept()
    {
        if (_pole.Text.Trim().Length == 0) throw new ArgumentException(T("Choisissez votre clé de récupération, ou créez-la.", "Choose your recovery key, or create it."));
        PoleRecovery = RecoveryKeyFiles.ReadPublic(_pole.Text.Trim());
        LastResortKey = _lastResort.Text.Trim().Length == 0 ? null : RecoveryKeyFiles.ReadPublic(_lastResort.Text.Trim());
        return true;
    }
}

/// <summary>
/// Responsable d'un service (nouveau service ou changement), ou nouveau responsable des services : personne choisie, empreinte lue
/// de vive voix, et sa clé publique de récupération (fichier .pub.json qu'elle a créé sur son poste).
/// </summary>
internal sealed class ServiceManagerDialog : SimpleDialog
{
    private readonly IdentityStore _store;
    private readonly string? _existing;
    private readonly bool _pole;
    private readonly TextBox _name = new() { Width = 360 };
    private readonly PersonPicker _who;
    private readonly TextBox _fingerprint = new() { Width = 360, CharacterCasing = CharacterCasing.Upper };
    private readonly TextBox _recovery = new() { Width = 360 };
    private readonly ComboBox? _poleChoice;
    private readonly bool _poleEntry;
    private readonly CheckBox _temporary = new() { AutoSize = true, MaximumSize = new Size(560, 0),
        Text = T("À titre provisoire : ce rôle sera transmis plus tard à la personne prévue",
                 "Provisionally: this role will be handed over later to the intended person") };

    /// <param name="pole">Passation du rôle de responsable des services.</param>
    /// <param name="poles">Ajout d'un service : pôles proposés ; <paramref name="allowNoPole"/> ajoute « aucun pôle ».</param>
    /// <param name="poleEntry">Pôle (ajout si <paramref name="existing"/> est null, sinon changement de responsable).</param>
    public ServiceManagerDialog(IdentityStore store, string? existing, bool pole = false, IReadOnlyList<string>? poles = null, bool allowNoPole = true, bool poleEntry = false)
        : base(pole ? T("Nouveau responsable des services", "New departments manager")
               : poleEntry ? (existing is null ? T("Ajouter un pôle", "Add a pole") : T($"Responsable du pôle « {existing} »", $"Manager of the \"{existing}\" pole"))
               : existing is null ? T("Ajouter un service", "Add a department") : T($"Responsable du service « {existing} »", $"Manager of the \"{existing}\" department"),
               pole ? T("Transmettre", "Hand over") : existing is null ? T("Ajouter", "Add") : T("Enregistrer", "Save"))
    {
        _store = store;
        _existing = existing;
        _pole = pole;
        _poleEntry = poleEntry;
        _who = new PersonPicker(store, domain: !PcIdentity.HasOffDomainIdentity, offDomain: PcIdentity.OffDomainAllowed);
        if (existing is null && !pole) AddRow(poleEntry ? T("Nom du pôle :", "Pole name:") : T("Nom du service :", "Department name:"), _name);
        if (existing is null && !pole && !poleEntry && poles is { Count: > 0 })
        {
            _poleChoice = new ComboBox { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
            if (allowNoPole) _poleChoice.Items.Add(T("(aucun pôle)", "(no pole)"));
            foreach (var name in poles) _poleChoice.Items.Add(name);
            _poleChoice.SelectedIndex = 0;
            _allowNoPole = allowNoPole;
            AddRow(T("Pôle :", "Pole:"), _poleChoice);
        }
        AddFull(new Label { Text = pole ? T("Nouveau responsable des services :", "New departments manager:") : poleEntry ? T("Responsable du pôle (cadre de pôle) :", "Pole manager:") : T("Responsable du service :", "Department manager:"), AutoSize = true });
        AddFull(_who);
        if (!pole)
        {
            // Responsable pas encore connu (ou sans clé) : soi-même, avec une clé réservée, marquée provisoire, à attribuer plus tard.
            var later = new Button { AutoSize = true, Text = T("Créer une clé provisoire et attribuer plus tard…", "Create a provisional key and assign later…") };
            later.Click += (_, _) => AssignLater();
            AddFull(Theme.Row(later));
            AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Theme.Muted, Text = T(
                "Vous en serez responsable en attendant. Ce bouton crée la clé de récupération réservée à ce rôle (obligatoire, même provisoire) et vous désigne : rien d'autre à remplir. " +
                "Le moment venu : « Changer de responsable… », puis détruisez la clé provisoire.",
                "You will be its manager meanwhile. This button creates the recovery key reserved for this role (required, even provisionally) and appoints you: nothing else to fill in. " +
                "When the time comes: \"Change manager…\", then destroy the provisional key.") });
        }
        AddRow(T("Empreinte lue :", "Fingerprint read:"), _fingerprint, new Label { AutoSize = true, ForeColor = Theme.Muted, Anchor = AnchorStyles.Left, Text = T("(inutile si c'est vous)", "(not needed if it is you)") });
        var mine = new Button { Text = T("Créer ma clé…", "Create my key…"), AutoSize = true };
        // Rôle provisoire : la clé créée ici est réservée à ce rôle (nom « … - provisoire »), jamais la clé personnelle.
        mine.Click += (_, _) =>
        {
            var label = _temporary.Checked ? (ServiceName.Length > 0 ? ServiceName : Environment.UserName) + ServicesForm.ProvisionalSuffix : Environment.UserName;
            if (RecoveryKeyDialog.Run(this, label) is { } path) _recovery.Text = path;
        };
        AddRow(T("Sa clé de récupération :", "Their recovery key:"), _recovery, CreateServicesDialog.Pair(ServicesForm.BrowsePublic(_recovery), mine));
        // Provisoire ou définitif : simple mention « - provisoire » au nom de la clé dans la liste signée (aucun changement
        // de format ; la clé est toujours reconnue par sa clé publique). La case suit le nom du fichier choisi, modifiable.
        AddFull(_temporary);
        var keyHelp = new Label { AutoSize = true, MaximumSize = new Size(560, 0) };
        void ApplyTemporary()
        {
            mine.Text = _temporary.Checked ? T("Créer la clé provisoire…", "Create the provisional key…") : T("Créer ma clé…", "Create my key…");
            keyHelp.ForeColor = _temporary.Checked ? Theme.Warning : Theme.Muted;
            keyHelp.Text = _temporary.Checked
                ? T("Clé de récupération : OUI, elle est obligatoire, même à titre provisoire. Les dossiers " + (_pole ? "des services sans pôle" : _poleEntry ? "du pôle" : "du service") + " sont protégés pour elle dès maintenant ; sans elle, son responsable ne pourrait rien récupérer.\n" +
                    "Créez une clé RÉSERVÉE à ce rôle (« Créer la clé provisoire… », ou la personne qui assure l'intérim en crée une sur son poste), et non votre clé personnelle : " +
                    "à la passation, les dossiers seront ré-emballés pour la clé du titulaire, puis la clé provisoire sera détruite (fichier .prive.json et code papier).",
                    "Recovery key: YES, it is required, even provisionally. The folders of " + (_pole ? "the departments without a pole" : _poleEntry ? "the pole" : "the department") + " are protected for it from now on; without it, its manager could not recover anything.\n" +
                    "Create a key RESERVED for this role (\"Create the provisional key…\", or the person acting in the meantime creates one on their PC), not your own key: " +
                    "at the handover, the folders will be re-wrapped for the holder's key, then the provisional key will be destroyed (.prive.json file and paper code).")
                : T("Un rôle provisoire est signalé à son détenteur (« À attribuer plus tard ») et dans les listes. Le moment venu, il le transmet, puis détruit la clé utilisée.",
                    "A provisional role is shown to its holder (\"To assign later\") and in the lists. When the time comes, they hand it over, then destroy the key used.");
        }
        _temporary.CheckedChanged += (_, _) => ApplyTemporary();
        ApplyTemporary();
        AddFull(keyHelp);
        _recovery.TextChanged += (_, _) =>
        {
            try { if (File.Exists(_recovery.Text.Trim())) _temporary.Checked = ServicesForm.IsProvisional(RecoveryKeyFiles.ReadPublic(_recovery.Text.Trim())); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException or FormatException) { }
        };
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T("1. La personne lit son empreinte (« Mon empreinte » dans son agent) de vive voix ou en face à face : saisissez au moins 32 caractères (8 groupes).\n" +
                     "2. Sur son poste, elle crée sa clé de récupération (« Services et responsables… » > « Créer ma clé de récupération… »), recopie le code papier et vous donne le fichier .pub.json (clé USB, partage). " +
                     "Le fichier .prive.json et le code restent chez elle.\n" +
                     "3. Si c'est vous (votre propre service), cliquez sur « Créer ma clé… » : utilisez une clé distincte de celle du responsable des services.",
                     "1. The person reads their fingerprint (\"My fingerprint\" in their agent) aloud or face to face: enter at least 32 characters (8 groups).\n" +
                     "2. On their PC, they create their recovery key (\"Departments and managers…\" > \"Create my recovery key…\"), write down the paper code and give you the .pub.json file (USB drive, share). " +
                     "The .prive.json file and the code stay with them.\n" +
                     "3. If it is you (your own department), click \"Create my key…\": use a key separate from the departments manager's."),
        });
    }

    private readonly bool _allowNoPole;
    /// <summary>Responsable provisoire : soi-même, avec une clé créée pour l'occasion (« … - provisoire »).</summary>
    public bool Provisional { get; private set; }
    public string ServiceName => _existing ?? _name.Text.Trim();

    private void AssignLater()
    {
        Status.Text = "";
        if (_existing is null && ServiceName.Length == 0) { Status.Text = _poleEntry ? T("Donnez d'abord un nom au pôle.", "Give the pole a name first.") : T("Donnez d'abord un nom au service.", "Give the department a name first."); return; }
        if (RecoveryKeyDialog.Run(this, ServiceName + ServicesForm.ProvisionalSuffix) is not { } path) return;
        _recovery.Text = path;
        Provisional = true;
        _temporary.Checked = true;
        (AcceptButton as Button)?.PerformClick();
    }
    /// <summary>Pôle choisi pour un nouveau service, ou null.</summary>
    public string? Pole => _poleChoice is null || (_allowNoPole && _poleChoice.SelectedIndex == 0) ? null : (string)_poleChoice.SelectedItem!;
    public string? Sid { get; private set; }
    public byte[]? SigningKey { get; private set; }
    public RecoveryPublicKey? Recovery { get; private set; }

    /// <summary>
    /// Se désigner soi-même : la clé de signature vient de sa propre identité, ouverte sur ce poste, et non de l'annuaire du
    /// partage ; aucune empreinte à lire. Null pour une autre personne.
    /// </summary>
    private byte[]? OwnKey(string sid)
    {
        var protector = PcIdentity.For(_store);
        if (sid != protector.CurrentUserSid) return null;
        using var key = _store.OpenOwn(protector);
        return key.PublicKey;
    }

    protected override bool Accept()
    {
        if (_existing is null && !_pole && ServiceName.Length == 0) throw new ArgumentException(_poleEntry ? T("Donnez un nom au pôle.", "Give the pole a name.") : T("Donnez un nom au service.", "Give the department a name."));
        Sid = Provisional ? PcIdentity.For(_store).CurrentUserSid
            : _who.ResolveSid() ?? throw new ArgumentException(_who.TypedText.Length == 0 ? T("Choisissez une personne dans la liste.", "Choose a person from the list.") : T("Compte introuvable dans le domaine.", "Account not found in the domain."));
        SigningKey = OwnKey(Sid) ?? ServiceRules.VerifiedKey(_store, Sid, _fingerprint.Text);
        if (_recovery.Text.Trim().Length == 0) throw new ArgumentException(T("Choisissez le fichier .pub.json de sa clé de récupération.", "Choose the .pub.json file of their recovery key."));
        Recovery = ServicesForm.WithProvisional(RecoveryKeyFiles.ReadPublic(_recovery.Text.Trim()), _temporary.Checked);
        return true;
    }
}

/// <summary>Pôle d'un service existant : un des pôles, ou aucun.</summary>
internal sealed class PoleChoiceDialog : SimpleDialog
{
    private readonly ComboBox _choice = new() { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };

    public PoleChoiceDialog(string service, IReadOnlyList<string> poles, string? current)
        : base(T($"Pôle du service « {service} »", $"Pole of the \"{service}\" department"), T("Enregistrer", "Save"))
    {
        _choice.Items.Add(T("(aucun pôle : responsable des services)", "(no pole: departments manager)"));
        foreach (var p in poles) _choice.Items.Add(p);
        _choice.SelectedIndex = current is null ? 0 : Math.Max(0, poles.ToList().IndexOf(current) + 1);
        AddRow(T("Pôle :", "Pole:"), _choice);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Theme.Muted, Text = T(
            "Les dossiers du service seront récupérables par son responsable et par le responsable du pôle choisi (sans pôle : le responsable des services). Les agents ré-emballent les dossiers.",
            "The department's folders will be recoverable by its manager and by the chosen pole's manager (no pole: the departments manager). The agents re-wrap the folders.") });
    }

    public string? Pole => _choice.SelectedIndex <= 0 ? null : (string)_choice.SelectedItem!;

    protected override bool Accept() => true;
}

/// <summary>Clé de dernier recours déjà créée : son fichier .pub.json (ajout ou remplacement).</summary>
internal sealed class LastResortDialog : SimpleDialog
{
    private readonly TextBox _file = new() { Width = 360 };
    public LastResortDialog(RecoveryPublicKey? current)
        : base(current is null ? T("Ajouter une clé de dernier recours déjà créée", "Add an existing last-resort key") : T("Remplacer la clé de dernier recours", "Replace the last-resort key"),
               current is null ? T("Ajouter", "Add") : T("Remplacer", "Replace"))
    {
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = (current is null ? T("Aucune clé actuellement.", "No key currently.") : T($"Clé actuelle : « {current.Label} ».", $"Current key: \"{current.Label}\".")) + " " +
            T("Elle est détenue par la direction et ouvre aussi les dossiers personnels ; son usage est signalé à la personne concernée.", "It is held by management and also opens personal folders; its use is reported to the person concerned.") });
        AddRow(T("Nouvelle clé (.pub.json) :", "New key (.pub.json):"), _file, ServicesForm.BrowsePublic(_file));
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Theme.Muted, Text = T(
            "La personne de la direction crée cette clé sur son poste (« Créer ma clé de récupération… ») et vous donne seulement le fichier .pub.json.",
            "The management person creates this key on their PC (\"Create my recovery key…\") and gives you only the .pub.json file.") });
    }

    public RecoveryPublicKey? Key { get; private set; }

    protected override bool Accept()
    {
        if (_file.Text.Trim().Length == 0) throw new ArgumentException(T("Choisissez le fichier .pub.json.", "Choose the .pub.json file."));
        Key = RecoveryKeyFiles.ReadPublic(_file.Text.Trim());
        return true;
    }
}

/// <summary>Changement demandé dans la fenêtre des membres : ajout, retrait, ou changement de type (<c>Retype</c>).</summary>
internal readonly record struct MemberChange(string Sid, bool Member, bool Shared, bool Retype, Core.Fleet.FleetSettings? Settings = null);

/// <summary>
/// Membres d'un service (sans accès aux dossiers) : liste, ajout et retrait, chacun une version signée. À l'ajout, on
/// précise si le membre est une personne ou un identifiant partagé du service (session commune d'un poste de soins…).
/// </summary>
internal sealed class ServiceMembersDialog : Form
{
    private readonly ListBox _list = new() { Width = 460, Height = 220, IntegralHeight = false };
    private readonly IdentityStore _store;
    private readonly Func<MemberChange, ServiceEntry?> _change;
    private readonly Button _retype = new() { AutoSize = true };
    private readonly Button _settings = new() { AutoSize = true };
    private readonly bool _canEdit;
    private ServiceEntry _service;

    public ServiceMembersDialog(ServiceEntry service, IdentityStore store, bool canEdit, Func<MemberChange, ServiceEntry?> change)
    {
        _service = service;
        _store = store;
        _change = change;
        _canEdit = canEdit;
        Text = T($"Membres du service « {service.Name} »", $"Members of the \"{service.Name}\" department");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(460, 0), Text = T($"Responsable : {People.Name(service.CadreSid)}. Les membres ne reçoivent aucun accès : ce service leur est proposé par défaut quand ils créent un dossier.",
            $"Manager: {People.Name(service.CadreSid)}. Members receive no access: this department is suggested by default when they create a folder.") });
        layout.Controls.Add(_list);
        var buttons = new FlowLayoutPanel { AutoSize = true };
        var add = new Button { Text = T("Ajouter…", "Add…"), AutoSize = true, Enabled = canEdit };
        var remove = new Button { Text = T("Retirer", "Remove"), AutoSize = true, Enabled = canEdit };
        var close = new Button { Text = T("Fermer", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        _settings.Text = T("Réglages…", "Settings…");
        buttons.Controls.AddRange([add, remove, _retype, _settings, close]);
        layout.Controls.Add(buttons);
        if (!canEdit) layout.Controls.Add(new Label { AutoSize = true, ForeColor = Theme.Muted, Text = T("Seuls le responsable de ce service et le responsable des services modifient les membres.", "Only this department's manager and the departments manager change the members.") });
        Controls.Add(layout);
        CancelButton = close;
        add.Click += (_, _) => Add();
        remove.Click += (_, _) => Remove();
        _retype.Click += (_, _) => Retype();
        _settings.Click += (_, _) => EditSettings();
        _list.DoubleClick += (_, _) => EditSettings();
        _list.SelectedIndexChanged += (_, _) => UpdateRetype();
        Fill();
    }

    private string? SelectedSid => _list.SelectedIndex >= 0 && _list.SelectedIndex < _service.Members.Count ? _service.Members[_list.SelectedIndex] : null;

    private void Fill()
    {
        _list.Items.Clear();
        foreach (var m in _service.Members)
        {
            var settings = _service.SettingsOf(m);
            _list.Items.Add((_service.IsShared(m) ? People.Name(m) : People.Name(m) + T(" — personne", " — person"))
                + (settings.IsEmpty ? "" : T(" — imposé : ", " — enforced: ") + settings.Describe()));
        }
        UpdateRetype();
    }

    private void UpdateRetype()
    {
        bool shared = SelectedSid is { } sid && _service.IsShared(sid);
        _retype.Text = shared ? T("C'est une personne", "It is a person") : T("C'est un identifiant partagé", "It is a shared account");
        _retype.Enabled = _canEdit && SelectedSid is not null;
        _settings.Enabled = _canEdit && SelectedSid is not null;
    }

    /// <summary>Réglages imposés à ce membre par les responsables (0.17.0) ; l'installateur du parc garde le dernier mot.</summary>
    private void EditSettings()
    {
        if (!_canEdit || SelectedSid is not { } sid) return;
        var current = _service.SettingsOf(sid);
        using var dlg = new PersonSettingsDialog(T($"Réglages de {People.Name(sid)} — {_service.Name}", $"Settings of {People.Name(sid)} — {_service.Name}"),
            T("Réglages imposés à ce membre sur ses postes. « Libre » : la personne choisit. L'installateur du parc garde le dernier mot ; si la personne est dans plusieurs services, le réglage le plus strict s'applique.",
              "Settings enforced on this member's PCs. \"Free\": the person chooses. The fleet installer has the last word; if the person is in several departments, the strictest setting applies."),
            new SettingsEditor(forException: false, managerOnly: true), current);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Settings == current) return;
        Apply(new MemberChange(sid, true, _service.IsShared(sid), false, dlg.Settings));
    }

    private void Add()
    {
        using var dlg = new PickPersonDialog(_store, T("Ajouter un membre", "Add a member"), sid => _service.Members.Contains(sid) || sid == _service.CadreSid, askKind: true);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Apply(new MemberChange(dlg.Sid!, true, dlg.Shared, false));
    }

    private void Remove()
    {
        if (SelectedSid is not { } sid) return;
        Apply(new MemberChange(sid, false, false, false));
    }

    private void Retype()
    {
        if (SelectedSid is not { } sid) return;
        Apply(new MemberChange(sid, true, !_service.IsShared(sid), true));
    }

    private void Apply(MemberChange change)
    {
        if (_change(change) is { } updated) _service = updated;
        Fill();
    }
}

/// <summary>Choix d'une personne, sans empreinte (pour ce qui ne donne aucun accès, comme l'appartenance à un service).</summary>
internal sealed class PickPersonDialog : SimpleDialog
{
    private readonly PersonPicker _who;

    private readonly RadioButton? _shared;

    /// <param name="askKind">Demander tout de suite s'il s'agit d'une personne ou d'un identifiant partagé du service.</param>
    public PickPersonDialog(IdentityStore store, string title, Func<string, bool>? exclude = null, bool askKind = false) : base(title, T("Ajouter", "Add"))
    {
        _who = new PersonPicker(store, exclude, domain: !PcIdentity.HasOffDomainIdentity, offDomain: PcIdentity.OffDomainAllowed);
        AddFull(_who);
        if (!askKind) return;
        var person = new RadioButton { AutoSize = true, Checked = true, Text = T("Une personne (compte individuel)", "A person (individual account)") };
        var shared = new RadioButton { AutoSize = true, Text = T("Un identifiant partagé du service (session commune d'un poste de soins…)", "A shared account of the department (common session on a ward PC…)") };
        var kind = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        kind.Controls.Add(new Label { AutoSize = true, Text = T("Ce membre est :", "This member is:") });
        kind.Controls.AddRange([person, shared]);
        _shared = shared;
        kind.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(500, 0), ForeColor = Theme.Muted, Text = T(
            "Un identifiant partagé est affiché comme tel partout. Il ne peut pas avoir de dossier personnel, ni administrer un dossier, ni être responsable.",
            "A shared account is shown as such everywhere. It cannot have a personal folder, administer a folder, or be a manager.") });
        AddFull(kind);
    }

    public string? Sid { get; private set; }

    /// <summary>Le membre ajouté est un identifiant partagé du service (seulement si <c>askKind</c>).</summary>
    public bool Shared => _shared?.Checked == true;

    protected override bool Accept()
    {
        Sid = _who.ResolveSid() ?? throw new ArgumentException(_who.TypedText.Length == 0 ? T("Choisissez une personne dans la liste.", "Choose a person from the list.") : T("Compte introuvable dans le domaine.", "Account not found in the domain."));
        return true;
    }
}

/// <summary>Nom de l'organisation (0.23.0) : vide pour le retirer.</summary>
internal sealed class OrganisationNameDialog : SimpleDialog
{
    private readonly TextBox _name = new() { Width = 360, MaxLength = 120 };

    public OrganisationNameDialog(string? current) : base(T("Nom de l'organisation", "Organisation name"), T("Enregistrer", "Save"))
    {
        _name.Text = current ?? "";
        AddRow(T("Nom :", "Name:"), _name);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Theme.Muted, Text = T(
            "Par exemple « Hôpital A » ou « GHT X ». Il est signé avec la liste et affiché sur chaque poste. Les agents antérieurs à 0.23.0 refusent une liste nommée : mettez d'abord les postes à jour.",
            "For example \"Hospital A\" or \"Group X\". It is signed with the list and shown on every PC. Agents older than 0.23.0 refuse a named list: update the PCs first.") });
    }

    public new string? Name => _name.Text.Trim().Length == 0 ? null : _name.Text.Trim();

    protected override bool Accept() => true;
}
