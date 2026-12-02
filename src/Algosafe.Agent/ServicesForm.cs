using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// « Services et responsables… » : la liste des services signée (qui est responsable des services, responsable de chaque
/// service, membres), visible par tous. Le responsable des services ajoute des services, change leurs responsables,
/// transmet son rôle et règle la clé de dernier recours ; un responsable de service gère les membres de son service.
/// Chaque modification est une nouvelle version signée, vérifiée par tous les agents (mêmes règles que l'outil).
/// </summary>
internal sealed class ServicesForm : SectionForm
{
    private readonly string _path;
    private readonly IdentityStore _store;
    private readonly string _mySid;
    private ServiceDirectory? _services;
    private readonly ListBox _list;
    private readonly ListBox _poles;
    private readonly Action<IWin32Window>? _recover;

    /// <param name="recover">« Récupérer des fichiers… » (clé de récupération d'un responsable) ; absent dans les essais.</param>
    public ServicesForm(string path, IdentityStore store, string mySid, Action<IWin32Window>? recover = null)
        : base(T("Algosafe — services et responsables", "Algosafe — departments and managers"), new Size(860, 560))
    {
        _path = path;
        _store = store;
        _mySid = mySid;
        _recover = recover;
        People.Learn(store);
        _list = Theme.List(S(30));
        _list.DoubleClick += (_, _) => Members();
        _poles = Theme.List(S(30));
        Reload();
    }

    /// <summary>Fin du nom d'une clé de récupération provisoire (rôle à attribuer plus tard) ; le nom fait partie de la liste signée.</summary>
    internal const string ProvisionalSuffix = " - provisoire";
    internal static bool IsProvisional(RecoveryPublicKey k) => k.Label.EndsWith("provisoire", StringComparison.OrdinalIgnoreCase);
    /// <summary>Ajoute ou retire la mention « - provisoire » au nom de la clé (même clé publique).</summary>
    internal static RecoveryPublicKey WithProvisional(RecoveryPublicKey k, bool provisional)
    {
        if (provisional == IsProvisional(k)) return k;
        if (provisional) return k with { Label = k.Label.TrimEnd() + ProvisionalSuffix };
        var label = k.Label.TrimEnd();
        label = label[..^"provisoire".Length].TrimEnd(' ', '-', '(', '–');
        return k with { Label = label.Length == 0 ? k.Label : label };
    }
    private static string Tag(RecoveryPublicKey k) => IsProvisional(k) ? T(" (provisoire)", " (provisional)") : "";

    /// <summary>Rappel après une désignation provisoire.</summary>
    private void RemindProvisional(ServiceManagerDialog dlg, string what)
    {
        if (!dlg.Provisional) return;
        MessageBox.Show(this, T($"Vous êtes responsable de {what} à titre provisoire, avec la clé « {dlg.Recovery!.Label} ».\n\n" +
                "Le moment venu : sélectionnez-le, « Changer de responsable… », puis, une fois les dossiers ré-emballés (une bulle le signale), détruisez cette clé (fichier .prive.json et code papier).",
                $"You are the manager of {what} provisionally, with the key \"{dlg.Recovery!.Label}\".\n\n" +
                "When the time comes: select it, \"Change manager…\", then, once the folders are re-wrapped (a notification says so), destroy this key (.prive.json file and paper code)."),
            "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private ServiceListRecord? Listing => _services?.Current;
    private bool IsPole => Listing?.PoleSid == _mySid;
    private PoleEntry? SelectedPole => _poles.SelectedIndex >= 0 && Listing is { } c ? c.PoleList.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ElementAt(_poles.SelectedIndex) : null;
    /// <summary>Pôles que je gère (responsable de pôle).</summary>
    private List<string> MyPoles => Listing?.PolesManagedBy(_mySid).Select(p => p.Name).ToList() ?? [];
    private ServiceEntry? Selected => _list.SelectedIndex >= 0 && Listing is { } c ? c.Services.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ElementAt(_list.SelectedIndex) : null;

    /// <summary>Relit la liste sur le partage et reconstruit les sections.</summary>
    private void Reload(string? keep = null)
    {
        _services = ServiceDirectory.Exists(_path) ? ServiceDirectory.LoadPinned(_path, PinStore.Default()) : null;
        if (_services is not null) People.SetShared("services:" + _path, _services.Current.SharedAccounts());
        ClearSections(bottomToo: true);
        int width = S(520);
        if (Listing is not { } l)
        {
            var intro = Stack(Theme.Card(T("Aucune liste des services sur ce partage", "No department list on this share"), width + S(28),
                Theme.Label(T("La liste des services dit qui peut récupérer les dossiers de chaque service : le responsable du service et le responsable des services. " +
                              "Sans elle, chaque créateur de dossier donne lui-même les clés de récupération, et seuls les dossiers personnels sont simples à créer.",
                              "The department list says who can recover each department's folders: the department manager and the departments manager. " +
                              "Without it, each folder creator gives the recovery keys themselves, and only personal folders are simple to create."), Theme.Muted, maxWidth: width),
                Theme.Label(T("La personne qui la crée devient responsable des services. Il lui faut d'abord sa clé de récupération (bouton en bas à gauche).",
                              "The person who creates it becomes the departments manager. They first need their recovery key (button at the bottom left)."), maxWidth: width),
                Theme.Label(T("Vous pouvez aussi la créer à titre provisoire, pour démarrer avec vos propres services, puis transmettre ce rôle plus tard à la personne prévue : l'empreinte de la liste ne changera pas.",
                              "You can also create it provisionally, to start with your own departments, then hand this role over later to the intended person: the list fingerprint will not change."), Theme.Muted, maxWidth: width),
                Theme.Row(Theme.Button(T("Créer la liste des services…", "Create the department list…"), Create, primary: true))));
            AddSection(new Section("general", Theme.Icon.Home, T("Général", "General"), T("Services et responsables", "Departments and managers"), () => intro));
            AddNavAction(Theme.Icon.Key, T("Créer ma clé de récupération…", "Create my recovery key…"), () => RecoveryKeyDialog.Run(this, People.Name(_mySid)), bottom: true);
        if (_recover is not null) AddNavAction(Theme.Icon.Folder, T("Récupérer des fichiers…", "Recover files…"), () => _recover(this), bottom: true);
            Select(0);
            return;
        }

        var myRoles = new List<string>();
        if (IsPole) myRoles.Add(T("responsable des services", "departments manager"));
        foreach (var po in l.PolesManagedBy(_mySid)) myRoles.Add(T($"responsable du pôle « {po.Name} »", $"manager of the \"{po.Name}\" pole"));
        foreach (var s in l.Services.Where(s => s.CadreSid == _mySid)) myRoles.Add(T($"responsable du service « {s.Name} »", $"manager of the \"{s.Name}\" department"));
        foreach (var s in l.Services.Where(s => s.Members.Contains(_mySid))) myRoles.Add(T($"membre du service « {s.Name} »", $"member of the \"{s.Name}\" department"));
        var fp = new TextBox { ReadOnly = true, Width = width, Font = new Font(FontFamily.GenericMonospace, 10f), BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Background,
            Text = FleetFingerprintDialog.Format(Convert.ToHexString(_services!.Versions[0].Hash())) };
        var cards = new List<Control>
        {
            Theme.Card(T("Votre rôle", "Your role"), width + S(28), Theme.Label(myRoles.Count == 0 ? T("Aucun rôle dans la liste des services.", "No role in the department list.") : Capitalize(string.Join(", ", myRoles)) + ".", maxWidth: width),
                Theme.Label(ToAssign(l) is { Count: > 0 } todo
                    ? T($"À attribuer plus tard (clé provisoire) : {string.Join(", ", todo)}. « Changer de responsable… » le moment venu.", $"To assign later (provisional key): {string.Join(", ", todo)}. \"Change manager…\" when the time comes.")
                    : "", Theme.Warning, maxWidth: width)),
            Theme.Card(T("Responsable des services", "Departments manager"), width + S(28),
                Theme.Label(People.Name(l.PoleSid) + (IsPole ? T(" (vous)", " (you)") : "") + Tag(l.PoleRecovery), font: Theme.Bold, maxWidth: width),
                Theme.Label(T($"Empreinte {FolderAccess.Fingerprint(l.PoleSigningKey)}", $"Fingerprint {FolderAccess.Fingerprint(l.PoleSigningKey)}"), Theme.Muted, maxWidth: width),
                Theme.Label(T($"Clé de récupération : « {l.PoleRecovery.Label} »", $"Recovery key: \"{l.PoleRecovery.Label}\""), Theme.Muted, maxWidth: width),
                Theme.Label(T("Crée les pôles et désigne leurs responsables, ajoute des services, et récupère les dossiers des services qui ne dépendent d'aucun pôle.", "Creates the poles and appoints their managers, adds departments, and recovers the folders of the departments that belong to no pole."), maxWidth: width)),
            LastResortCard(l, width),
            Theme.Card(T("Empreinte de la liste", "List fingerprint"), width + S(28),
                Theme.Label(T("À saisir à l'installation de chaque poste (« Organisation » de l'assistant, ou --empreinte).", "To enter when installing each PC (setup wizard \"Organisation\", or --empreinte)."), Theme.Muted, maxWidth: width),
                fp, Theme.Row(Theme.Link(T("Copier", "Copy"), () => { Clipboard.SetText(fp.Text); SetStatus(T("Empreinte copiée.", "Fingerprint copied.")); }))),
            Theme.Card(T("Version", "Version"), width + S(28), Theme.Label(T($"Version {l.Sequence} — {l.Change} ({l.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm})", $"Version {l.Sequence} — {l.Change} ({l.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm})"), maxWidth: width)),
        };
        if (IsPole) // carte « Responsable des services » : la passation se fait depuis elle
            cards[1].Controls.Add(Theme.Row(Theme.Button(T("Transmettre le rôle de responsable des services…", "Hand over the departments manager role…"), HandOver)));
        if (SafeProposal() is { } p)
            cards.Insert(1, Theme.Card(T("En attente d'une seconde signature", "Waiting for a second signature"), width + S(28),
                Theme.Label(T($"{p.Change}, signée par {string.Join(", ", p.Signatures.Select(x => People.Name(x.Sid)))}. Un autre responsable de service la contresigne avec « algosafe services pole ».",
                              $"{p.Change}, signed by {string.Join(", ", p.Signatures.Select(x => People.Name(x.Sid)))}. Another department manager countersigns it with \"algosafe services pole\"."), Theme.Warning, maxWidth: width)));
        var general = Stack([.. cards]);
        AddSection(new Section("general", Theme.Icon.Home, T("Général", "General"), T("Services et responsables", "Departments and managers"), () => general)
        {
            Subtitle = T("Liste signée par le responsable des services ; chaque poste la vérifie.", "List signed by the departments manager; every PC verifies it."),
        });

        _poles.Items.Clear();
        foreach (var po in l.PoleList.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            _poles.Items.Add(T($"{po.Name} — responsable : {People.Name(po.CadreSid)}{Tag(po.CadreRecovery)} — {l.Services.Count(s => s.Pole == po.Name)} service(s)", $"{po.Name} — manager: {People.Name(po.CadreSid)}{Tag(po.CadreRecovery)} — {l.Services.Count(s => s.Pole == po.Name)} department(s)"));
        AddSection(new Section("poles", Theme.Icon.Folder, T("Pôles", "Poles"), T("Pôles", "Poles"), () => _poles)
        {
            Fill = true, Badge = l.PoleList.Count.ToString(),
            Subtitle = T("Un pôle regroupe des services. Son responsable (cadre de pôle) gère ces services et récupère leurs dossiers, à la place du responsable des services.",
                         "A pole groups departments. Its manager manages those departments and recovers their folders, instead of the departments manager."),
            Actions = () => IsPole
                ? [Theme.Button(T("Ajouter un pôle…", "Add a pole…"), AddPole, primary: true), Theme.Button(T("Changer de responsable…", "Change manager…"), ChangePoleManager), Theme.Button(T("Retirer…", "Remove…"), RemovePole)]
                : [],
        });

        _list.Items.Clear();
        foreach (var s in l.Services.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            _list.Items.Add(s.Pole is null
                ? T($"{s.Name} — responsable : {People.Name(s.CadreSid)}{Tag(s.CadreRecovery)} — {s.Members.Count} membre(s)", $"{s.Name} — manager: {People.Name(s.CadreSid)}{Tag(s.CadreRecovery)} — {s.Members.Count} member(s)")
                : T($"{s.Name} (pôle {s.Pole}) — responsable : {People.Name(s.CadreSid)}{Tag(s.CadreRecovery)} — {s.Members.Count} membre(s)", $"{s.Name} ({s.Pole} pole) — manager: {People.Name(s.CadreSid)}{Tag(s.CadreRecovery)} — {s.Members.Count} member(s)"));
        AddSection(new Section("services", Theme.Icon.People, T("Services", "Departments"), T("Services", "Departments"), () => _list)
        {
            Fill = true, Badge = l.Services.Count.ToString(),
            Subtitle = T("Double-clic : membres du service. Être membre ne donne accès à aucun dossier : cela choisit le service proposé à la création d'un dossier.",
                         "Double-click: department members. Being a member gives access to no folder: it sets the department suggested when creating a folder."),
            Actions = () => IsPole
                ? [Theme.Button(T("Ajouter un service…", "Add a department…"), AddService, primary: true), Theme.Button(T("Changer de responsable…", "Change manager…"), ChangeCadre),
                   Theme.Button(T("Pôle…", "Pole…"), MoveService), Theme.Button(T("Membres…", "Members…"), Members)]
                : MyPoles.Count > 0
                ? [Theme.Button(T("Ajouter un service…", "Add a department…"), AddService, primary: true), Theme.Button(T("Changer de responsable…", "Change manager…"), ChangeCadre), Theme.Button(T("Membres…", "Members…"), Members)]
                : [Theme.Button(T("Membres…", "Members…"), Members)],
        });
        AddNavAction(Theme.Icon.Key, T("Créer ma clé de récupération…", "Create my recovery key…"), () => RecoveryKeyDialog.Run(this, People.Name(_mySid)), bottom: true);
        if (_recover is not null) AddNavAction(Theme.Icon.Folder, T("Récupérer des fichiers…", "Recover files…"), () => _recover(this), bottom: true);
        NavFooter = T($"Version {l.Sequence} de la liste", $"List version {l.Sequence}");
        Select(keep);
    }

    /// <summary>
    /// Carte « Clé de dernier recours » : ses boutons suivent l'état. Sans clé, le responsable des services la crée (ou ajoute
    /// celle que la direction a créée) ; avec une clé, il la remplace ou la retire, et la personne qui la détient l'utilise
    /// pour récupérer des fichiers.
    /// </summary>
    private FlowLayoutPanel LastResortCard(ServiceListRecord l, int width)
    {
        var content = new List<Control>();
        var buttons = new List<Control>();
        if (l.LastResort is null)
        {
            content.Add(Theme.Label(T("Pas encore créée.", "Not created yet."), font: Theme.Bold, maxWidth: width));
            content.Add(Theme.Label(T("Détenue par la direction, elle ouvre aussi les dossiers personnels, sur demande de la direction (procédure écrite). Facultative.",
                                      "Held by management, it also opens personal folders, at management's request (written procedure). Optional."), Theme.Muted, maxWidth: width));
            if (IsPole)
            {
                content.Add(Theme.Label(T("Créez-la ici en présence de la personne qui la détiendra (sur sa clé USB, code papier remis à elle seule), ou ajoutez le fichier .pub.json qu'elle a créé sur son poste.",
                                          "Create it here with the person who will hold it (on their USB drive, paper code handed to them only), or add the .pub.json file they created on their PC."), maxWidth: width));
                buttons.Add(Theme.Button(T("Créer la clé de dernier recours…", "Create the last-resort key…"), CreateLastResort, primary: true));
                buttons.Add(Theme.Button(T("Ajouter une clé déjà créée…", "Add an existing key…"), LastResort));
            }
            else
                content.Add(Theme.Label(T("Le responsable des services peut la créer.", "The departments manager can create it."), Theme.Muted, maxWidth: width));
        }
        else
        {
            content.Add(Theme.Label($"« {l.LastResort.Label} »", font: Theme.Bold, maxWidth: width));
            content.Add(Theme.Label(T("Ouvre aussi les dossiers personnels, sur demande de la direction (procédure écrite). Chaque usage est signalé à la personne concernée.",
                                      "Also opens personal folders, at management's request (written procedure). Each use is reported to the person concerned."), Theme.Muted, maxWidth: width));
            if (_recover is { } recover)
            {
                content.Add(Theme.Label(T("Pour l'utiliser : la personne qui la détient branche sa clé USB (fichier .prive.json) et saisit son code papier.",
                                          "To use it: the person who holds it plugs in their USB drive (.prive.json file) and enters their paper code."), maxWidth: width));
                buttons.Add(Theme.Button(T("Utiliser la clé de dernier recours…", "Use the last-resort key…"), () => recover(this)));
            }
            if (IsPole)
            {
                buttons.Add(Theme.Button(T("Remplacer…", "Replace…"), LastResort));
                buttons.Add(Theme.Button(T("Retirer…", "Remove…"), RemoveLastResort, danger: true));
            }
        }
        if (buttons.Count > 0) content.Add(Theme.Row([.. buttons]));
        return Theme.Card(T("Clé de dernier recours", "Last-resort key"), width + S(28), [.. content]);
    }

    /// <summary>Rôles que je tiens avec une clé provisoire.</summary>
    private List<string> ToAssign(ServiceListRecord l)
    {
        var todo = new List<string>();
        if (l.PoleSid == _mySid && IsProvisional(l.PoleRecovery)) todo.Add(T("responsable des services", "departments manager"));
        todo.AddRange(l.PoleList.Where(x => x.CadreSid == _mySid && IsProvisional(x.CadreRecovery)).Select(x => T($"pôle « {x.Name} »", $"\"{x.Name}\" pole")));
        todo.AddRange(l.Services.Where(x => x.CadreSid == _mySid && IsProvisional(x.CadreRecovery)).Select(x => T($"service « {x.Name} »", $"\"{x.Name}\" department")));
        return todo;
    }

    private ServiceListRecord? SafeProposal()
    {
        try { return _services?.Proposal; }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return null; }
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];

    private static FlowLayoutPanel Stack(params Control[] content)
    {
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Surface, Padding = new Padding(0, 6, 0, 0) };
        stack.Controls.AddRange(content);
        return stack;
    }

    private void Create()
    {
        using var dlg = new CreateServicesDialog(People.Name(_mySid));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Guarded(dlg.Provisional
            ? T("Liste des services créée : vous êtes responsable des services à titre provisoire. Ajoutez vos services avec une autre clé de récupération, puis « Transmettre le rôle de responsable des services… » le moment venu.",
                "Department list created: you are the departments manager provisionally. Add your departments with another recovery key, then \"Hand over the departments manager role…\" when the time comes.")
            : T("Liste des services créée : vous êtes responsable des services.", "Department list created: you are the departments manager."), () =>
        {
            var protector = PcIdentity.For(_store);
            using var key = _store.OpenOwn(protector);
            var created = ServiceDirectory.Create(_path, ServiceRules.Create(key, protector.CurrentUserSid, dlg.PoleRecovery!, dlg.LastResortKey));
            PinStore.Default().SetNamed(ServiceDirectory.PinName(_path), created.Versions[0].Hash());
            Program.Log($"[Services] Liste des services créée dans {_path}.");
        }, "general");
    }

    /// <summary>Signe et ajoute la version suivante, préparée sur la liste relue du partage.</summary>
    private void Sign(string done, Func<ServiceListRecord, ServiceListRecord> edit, string? keep = null) => Guarded(done, () =>
    {
        var services = ServiceDirectory.LoadPinned(_path, PinStore.Default());
        var protector = PcIdentity.For(_store);
        using var key = _store.OpenOwn(protector);
        var next = ServiceRules.Sign(edit(services.Current), protector.CurrentUserSid, key);
        services.Append(next);
        Program.Log($"[Services] Version {next.Sequence} : {next.Change}");
    }, keep);

    private void Guarded(string done, Action action, string? keep)
    {
        try
        {
            action();
            Reload(keep);
            SetStatus(done);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                       or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log("[Services] " + ex);
            try { Reload(keep); } catch (Exception) { }
            SetStatus(ex.Message, error: true);
        }
    }

    private void AddService()
    {
        // Responsable des services : n'importe quel pôle, ou aucun ; responsable de pôle : un de ses pôles.
        var choices = IsPole ? Listing?.PoleList.Select(p => p.Name).ToList() ?? [] : MyPoles;
        using var dlg = new ServiceManagerDialog(_store, null, poles: choices, allowNoPole: IsPole);
        if (dlg.ShowDialog(this) != DialogResult.OK || !DistinctFromPole(dlg.Recovery!)) return;
        Sign(T($"Service « {dlg.ServiceName} » ajouté. Les dossiers de ce service seront récupérables par {People.Name(dlg.Sid!)}.", $"Department \"{dlg.ServiceName}\" added. Its folders will be recoverable by {People.Name(dlg.Sid!)}."),
            l => ServiceRules.AddService(l, dlg.ServiceName, dlg.Sid!, dlg.SigningKey!, dlg.Recovery!, dlg.Pole), "services");
        if (Listing?.Service(dlg.ServiceName) is not null) RemindProvisional(dlg, T($"du service « {dlg.ServiceName} »", $"the \"{dlg.ServiceName}\" department"));
    }

    private void ChangeCadre()
    {
        if (Selected is not { } s) { SetStatus(T("Choisissez un service dans la liste.", "Choose a department in the list."), error: true); return; }
        if (Listing?.CanManage(_mySid, s) != true) { SetStatus(T("Ce service ne dépend pas de votre pôle.", "This department is not in your pole."), error: true); return; }
        using var dlg = new ServiceManagerDialog(_store, s.Name);
        if (dlg.ShowDialog(this) != DialogResult.OK || !DistinctFromPole(dlg.Recovery!)) return;
        Sign(T($"{People.Name(dlg.Sid!)} est responsable du service « {s.Name} ». Les agents des administrateurs de dossiers appliqueront sa clé de récupération.", $"{People.Name(dlg.Sid!)} is the manager of the \"{s.Name}\" department. The folder administrators' agents will apply their recovery key."),
            l => ServiceRules.ChangeCadre(l, s.Name, dlg.Sid!, dlg.SigningKey!, dlg.Recovery!), "services");
        if (Listing?.Service(s.Name)?.CadreRecovery.Label == dlg.Recovery!.Label) RemindProvisional(dlg, T($"du service « {s.Name} »", $"the \"{s.Name}\" department"));
    }

    /// <summary>
    /// Clé de récupération d'un service identique à celle du responsable des services : à éviter, surtout si ce rôle est provisoire,
    /// car la clé du responsable sortant doit pouvoir être détruite après la passation sans que le service perde la sienne.
    /// </summary>
    private bool DistinctFromPole(RecoveryPublicKey recovery)
    {
        if (Listing is not { } l || !l.PoleRecovery.PublicKey.AsSpan().SequenceEqual(recovery.PublicKey)) return true;
        return MessageBox.Show(this, T($"Cette clé de récupération est déjà celle du responsable des services (« {l.PoleRecovery.Label} »).\n\n" +
                "Si ce rôle est provisoire, créez plutôt une clé distincte pour le service : la clé du responsable des services devra être détruite après la passation.\n\nUtiliser quand même cette clé ?",
                $"This recovery key is already the departments manager's (\"{l.PoleRecovery.Label}\").\n\n" +
                "If that role is provisional, create a separate key for the department instead: the departments manager's key will have to be destroyed after the handover.\n\nUse this key anyway?"),
            "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
    }

    private void AddPole()
    {
        using var dlg = new ServiceManagerDialog(_store, null, poleEntry: true);
        if (dlg.ShowDialog(this) != DialogResult.OK || !DistinctFromPole(dlg.Recovery!)) return;
        Sign(T($"Pôle « {dlg.ServiceName} » ajouté, responsable : {People.Name(dlg.Sid!)}. Rattachez-y des services (« Services » > « Pôle… »).", $"Pole \"{dlg.ServiceName}\" added, manager: {People.Name(dlg.Sid!)}. Attach departments to it (\"Departments\" > \"Pole…\")."),
            l => ServiceRules.AddPole(l, dlg.ServiceName, dlg.Sid!, dlg.SigningKey!, dlg.Recovery!), "poles");
        if (Listing?.PoleNamed(dlg.ServiceName) is not null) RemindProvisional(dlg, T($"du pôle « {dlg.ServiceName} »", $"the \"{dlg.ServiceName}\" pole"));
    }

    private void ChangePoleManager()
    {
        if (SelectedPole is not { } p) { SetStatus(T("Choisissez un pôle dans la liste.", "Choose a pole in the list."), error: true); return; }
        using var dlg = new ServiceManagerDialog(_store, p.Name, poleEntry: true);
        if (dlg.ShowDialog(this) != DialogResult.OK || !DistinctFromPole(dlg.Recovery!)) return;
        Sign(T($"{People.Name(dlg.Sid!)} est responsable du pôle « {p.Name} ». Les dossiers de ses services seront ré-emballés avec sa clé de récupération.", $"{People.Name(dlg.Sid!)} is the manager of the \"{p.Name}\" pole. The folders of its departments will be re-wrapped with their recovery key."),
            l => ServiceRules.ChangePoleManager(l, p.Name, dlg.Sid!, dlg.SigningKey!, dlg.Recovery!), "poles");
        if (Listing?.PoleNamed(p.Name)?.CadreRecovery.Label == dlg.Recovery!.Label) RemindProvisional(dlg, T($"du pôle « {p.Name} »", $"the \"{p.Name}\" pole"));
    }

    private void RemovePole()
    {
        if (SelectedPole is not { } p) { SetStatus(T("Choisissez un pôle dans la liste.", "Choose a pole in the list."), error: true); return; }
        if (MessageBox.Show(this, T($"Retirer le pôle « {p.Name} » ?", $"Remove the \"{p.Name}\" pole?"), "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Sign(T($"Pôle « {p.Name} » retiré.", $"Pole \"{p.Name}\" removed."), l => ServiceRules.RemovePole(l, p.Name), "poles");
    }

    /// <summary>Rattache le service choisi à un pôle, ou à aucun (responsable des services seulement).</summary>
    private void MoveService()
    {
        if (Selected is not { } s) { SetStatus(T("Choisissez un service dans la liste.", "Choose a department in the list."), error: true); return; }
        if (Listing is not { } l || l.PoleList.Count == 0) { SetStatus(T("Créez d'abord un pôle (section « Pôles »).", "Create a pole first (\"Poles\" section)."), error: true); return; }
        using var dlg = new PoleChoiceDialog(s.Name, l.PoleList.Select(p => p.Name).ToList(), s.Pole);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Sign(dlg.Pole is null
                ? T($"Le service « {s.Name} » ne dépend plus d'aucun pôle. Ses dossiers seront ré-emballés.", $"The \"{s.Name}\" department no longer belongs to a pole. Its folders will be re-wrapped.")
                : T($"Le service « {s.Name} » est rattaché au pôle « {dlg.Pole} ». Ses dossiers seront ré-emballés avec la clé du responsable de pôle.", $"The \"{s.Name}\" department is attached to the \"{dlg.Pole}\" pole. Its folders will be re-wrapped with the pole manager's key."),
            x => ServiceRules.SetServicePole(x, s.Name, dlg.Pole), "services");
    }

    private void Members()
    {
        if (Selected is not { } s) { SetStatus(T("Choisissez un service dans la liste.", "Choose a department in the list."), error: true); return; }
        bool canEdit = IsPole || s.CadreSid == _mySid || Listing?.CanManage(_mySid, s) == true;
        using var dlg = new ServiceMembersDialog(s, _store, canEdit, change =>
        {
            var (sid, member, shared, retype, settings) = change;
            string name = People.Name(sid);
            if (settings is not null)
            {
                // Premier réglage imposé par un responsable : champ que les agents antérieurs à 0.17.0 ne connaissent pas.
                if (!settings.IsEmpty && Listing is { } l0 && l0.Services.All(x => x.MemberSettings is null) && !ConfirmMemberSettingsForOldAgents()) return null;
                Sign(settings.IsEmpty ? T($"Réglages de {name} retirés dans le service « {s.Name} ».", $"Settings of {name} removed in the \"{s.Name}\" department.")
                                      : T($"Réglages de {name} enregistrés : {settings.Describe()}.", $"Settings of {name} saved: {settings.Describe()}."),
                    l => ServiceRules.SetMemberSettings(l, s.Name, sid, settings), "services");
                return Listing?.Service(s.Name);
            }
            if (shared && Listing is { } current && !current.SharedAccounts().Any() && !ConfirmSharedForOldAgents()) return null;
            Sign(retype ? (shared ? T($"{name} est maintenant un identifiant partagé du service « {s.Name} ».", $"{name} is now a shared account of the \"{s.Name}\" department.")
                                  : T($"{name} est maintenant une personne du service « {s.Name} ».", $"{name} is now a person in the \"{s.Name}\" department."))
                 : member ? T($"{name} ajouté(e) au service « {s.Name} »{(shared ? " comme identifiant partagé" : "")}.", $"{name} added to the \"{s.Name}\" department{(shared ? " as a shared account" : "")}.")
                          : T($"{name} retiré(e) du service « {s.Name} ».", $"{name} removed from the \"{s.Name}\" department."),
                l => retype ? ServiceRules.SetShared(l, s.Name, sid, shared) : ServiceRules.SetMember(l, s.Name, sid, member, shared), "services");
            return Listing?.Service(s.Name);
        });
        dlg.ShowDialog(this);
    }

    /// <summary>
    /// Le premier identifiant partagé ajoute un champ que les agents antérieurs à 0.14.0 ne connaissent pas : ils
    /// refuseraient cette version de la liste des services (signature recalculée sans ce champ).
    /// </summary>
    private bool ConfirmMemberSettingsForOldAgents() => MessageBox.Show(this,
        T("Ce sont les premiers réglages imposés à un membre dans la liste des services.\n\nLes agents antérieurs à la version 0.17.0 refuseront la liste des services à partir de cette modification. " +
          "Vérifiez d'abord que tous les postes sont à jour (la fenêtre « Gérer le parc » de l'installateur affiche leurs versions).\n\nContinuer ?",
          "These are the first settings imposed on a member in the department list.\n\nAgents older than version 0.17.0 will refuse the department list from this change on. " +
          "First check that every PC is up to date (the installer's \"Manage the fleet\" window shows their versions).\n\nContinue?"),
        "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

    private bool ConfirmSharedForOldAgents() => MessageBox.Show(this,
        T("C'est le premier identifiant partagé de la liste des services.\n\nLes agents antérieurs à la version 0.14.0 refuseront la liste des services à partir de cette modification. " +
          "Vérifiez d'abord que tous les postes sont à jour (la fenêtre « Gérer le parc » de l'installateur affiche leurs versions).\n\nContinuer ?",
          "This is the first shared account in the department list.\n\nAgents older than version 0.14.0 will refuse the department list from this change on. " +
          "First check that every PC is up to date (the installer's \"Manage the fleet\" window shows their versions).\n\nContinue?"),
        "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

    private void HandOver()
    {
        using var dlg = new ServiceManagerDialog(_store, null, pole: true);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (MessageBox.Show(this, T($"Transmettre le rôle de responsable des services à {People.Name(dlg.Sid!)}{(IsProvisional(dlg.Recovery!) ? " à titre provisoire" : "")} ?\n\nVous ne pourrez plus modifier la liste des services ; seul le nouveau responsable pourra vous rendre ce rôle.",
                $"Hand over the departments manager role to {People.Name(dlg.Sid!)}{(IsProvisional(dlg.Recovery!) ? " provisionally" : "")}?\n\nYou will no longer be able to change the department list; only the new manager can give this role back to you."),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var oldKey = Listing?.PoleRecovery;
        Sign(T($"{People.Name(dlg.Sid!)} est maintenant responsable des services.", $"{People.Name(dlg.Sid!)} is now the departments manager."),
            l => ServiceRules.ChangePole(l, dlg.Sid!, dlg.SigningKey!, dlg.Recovery!), "general");
        if (oldKey is null || Listing?.PoleSid != dlg.Sid || oldKey.PublicKey.AsSpan().SequenceEqual(dlg.Recovery!.PublicKey)) return;
        // Clé encore utilisée par un service ou un pôle (ex. cadre de pôle qui transmet le rôle de responsable des services
        // mais reste responsable de son pôle) : à garder.
        bool stillUsed = Listing!.Services.Any(s => s.CadreRecovery.PublicKey.AsSpan().SequenceEqual(oldKey.PublicKey))
                      || Listing.PoleList.Any(p => p.CadreRecovery.PublicKey.AsSpan().SequenceEqual(oldKey.PublicKey));
        MessageBox.Show(this, T($"Les agents des administrateurs de dossiers vont ré-emballer chaque dossier avec la clé de récupération de {People.Name(dlg.Sid!)} (une bulle le signale).\n\n" +
                (stillUsed
                    ? $"L'ancienne clé « {oldKey.Label} » reste celle d'un service ou d'un pôle : gardez-la."
                    : $"Ensuite, si l'ancienne clé « {oldKey.Label} » était provisoire, détruisez-la (fichier .prive.json et code papier) : elle ouvrirait encore les fichiers écrits avant la passation."),
                $"The folder administrators' agents will re-wrap each folder with {People.Name(dlg.Sid!)}'s recovery key (a notification says so).\n\n" +
                (stillUsed
                    ? $"The former key \"{oldKey.Label}\" is still a department's or a pole's key: keep it."
                    : $"Then, if the former key \"{oldKey.Label}\" was provisional, destroy it (.prive.json file and paper code): it would still open the files written before the handover.")),
            "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>Ajoute (ou remplace) la clé de dernier recours à partir d'un fichier .pub.json déjà créé.</summary>
    private void LastResort()
    {
        using var dlg = new LastResortDialog(Listing?.LastResort);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Key is null) return;
        SetLastResort(dlg.Key);
    }

    /// <summary>Crée la clé de dernier recours sur ce poste (clé USB de la personne qui la détiendra), puis l'enregistre.</summary>
    private void CreateLastResort()
    {
        if (RecoveryKeyDialog.Run(this, T("dernier recours", "last resort"), lastResort: true) is not { } path) return;
        RecoveryPublicKey key;
        try { key = RecoveryKeyFiles.ReadPublic(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException or FormatException)
        {
            MessageBox.Show(this, ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        SetLastResort(key);
    }

    private void SetLastResort(RecoveryPublicKey key) =>
        Sign(T($"Clé de dernier recours « {key.Label} » enregistrée.", $"Last-resort key \"{key.Label}\" saved."), l => ServiceRules.SetLastResort(l, key), "general");

    private void RemoveLastResort()
    {
        if (Listing?.LastResort is not { } current) return;
        if (MessageBox.Show(this, T($"Retirer la clé de dernier recours « {current.Label} » ?\n\nLes dossiers seront ré-emballés sans elle ; elle ouvrira encore les fichiers écrits avant le retrait : détruisez-la ensuite (fichier .prive.json et code papier).",
                $"Remove the last-resort key \"{current.Label}\"?\n\nFolders will be re-wrapped without it; it will still open the files written before the removal: destroy it afterwards (.prive.json file and paper code)."),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        Sign(T("Clé de dernier recours retirée.", "Last-resort key removed."), l => ServiceRules.SetLastResort(l, null), "general");
    }

    /// <summary>Bouton « Parcourir… » qui choisit un fichier .pub.json.</summary>
    internal static Button BrowsePublic(TextBox target)
    {
        var b = new Button { Text = T("Parcourir…", "Browse…"), AutoSize = true };
        b.Click += (_, _) =>
        {
            using var f = new OpenFileDialog { Filter = T("Clé publique de récupération (*.pub.json)|*.pub.json|Tous les fichiers|*.*", "Recovery public key (*.pub.json)|*.pub.json|All files|*.*"), CheckFileExists = true };
            if (f.ShowDialog() == DialogResult.OK) target.Text = f.FileName;
        };
        return b;
    }
}

/// <summary>Création de la liste : clé de récupération du futur responsable des services, clé de dernier recours facultative.</summary>
internal sealed class CreateServicesDialog : SimpleDialog
{
    private readonly TextBox _pole = new() { Width = 360 };
    private readonly TextBox _lastResort = new() { Width = 360 };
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
                ? T("Ici, créez seulement la clé provisoire du responsable des services (« Créer la clé provisoire… »). Vous la détruirez après la passation.\n" +
                    "Votre clé personnelle de responsable de service se crée ensuite, quand vous ajoutez votre service (« Ajouter un service… » > « Créer ma clé… »). Ce sont deux clés différentes.",
                    "Here, create only the departments manager's provisional key (\"Create the provisional key…\"). You will destroy it after the handover.\n" +
                    "Your own department manager key is created afterwards, when you add your department (\"Add a department…\" > \"Create my key…\"). They are two different keys.")
                : T("Cochez cette case si une autre personne doit prendre ce rôle plus tard.", "Tick this box if someone else is to take this role later.");
            keyLabel.Text = p ? T("Clé provisoire du responsable des services :", "Departments manager's provisional key:") : T("Ma clé de récupération :", "My recovery key:");
            create.Text = p ? T("Créer la clé provisoire…", "Create the provisional key…") : T("Créer ma clé…", "Create my key…");
        }
        create.Click += (_, _) => { if (RecoveryKeyDialog.Run(this, _provisional.Checked ? T($"{Short(me)} - pôle provisoire", $"{Short(me)} - provisional departments manager") : me) is { } path) _pole.Text = path; };
        _provisional.CheckedChanged += (_, _) => ApplyMode();
        ApplyMode();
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
                "Vous en serez responsable en attendant, avec une clé réservée à ce rôle. Le moment venu : « Changer de responsable… », puis détruisez la clé provisoire.",
                "You will be its manager meanwhile, with a key reserved for this role. When the time comes: \"Change manager…\", then destroy the provisional key.") });
        }
        AddRow(T("Empreinte lue :", "Fingerprint read:"), _fingerprint, new Label { AutoSize = true, ForeColor = Theme.Muted, Anchor = AnchorStyles.Left, Text = T("(inutile si c'est vous)", "(not needed if it is you)") });
        var mine = new Button { Text = T("Créer ma clé…", "Create my key…"), AutoSize = true };
        mine.Click += (_, _) => { if (RecoveryKeyDialog.Run(this, Environment.UserName) is { } path) _recovery.Text = path; };
        AddRow(T("Sa clé de récupération :", "Their recovery key:"), _recovery, CreateServicesDialog.Pair(ServicesForm.BrowsePublic(_recovery), mine));
        // Provisoire ou définitif : simple mention « - provisoire » au nom de la clé dans la liste signée (aucun changement
        // de format ; la clé est toujours reconnue par sa clé publique). La case suit le nom du fichier choisi, modifiable.
        AddFull(_temporary);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Theme.Muted, Text = T(
            "Un rôle provisoire est signalé à son détenteur (« À attribuer plus tard ») et dans les listes. Le moment venu, il le transmet, puis détruit la clé utilisée.",
            "A provisional role is shown to its holder (\"To assign later\") and in the lists. When the time comes, they hand it over, then destroy the key used.") });
        _recovery.TextChanged += (_, _) =>
        {
            try { if (File.Exists(_recovery.Text.Trim())) _temporary.Checked = ServicesForm.IsProvisional(RecoveryKeyFiles.ReadPublic(_recovery.Text.Trim())); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException or FormatException) { }
        };
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T("1. La personne lit son empreinte (« Mon empreinte » dans son agent) de vive voix ou en face à face : saisissez au moins 16 caractères (4 groupes).\n" +
                     "2. Sur son poste, elle crée sa clé de récupération (« Services et responsables… » > « Créer ma clé de récupération… »), recopie le code papier et vous donne le fichier .pub.json (clé USB, partage). " +
                     "Le fichier .prive.json et le code restent chez elle.\n" +
                     "3. Si c'est vous (votre propre service), cliquez sur « Créer ma clé… » : utilisez une clé distincte de celle du responsable des services.",
                     "1. The person reads their fingerprint (\"My fingerprint\" in their agent) aloud or face to face: enter at least 16 characters (4 groups).\n" +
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
