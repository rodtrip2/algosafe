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
internal sealed partial class ServicesForm : SectionForm
{
    private string _path;
    /// <summary>Emplacement de la liste (il peut changer quand la liste est créée ou remise ailleurs).</summary>
    public string ServicesPath => _path;
    private readonly IdentityStore _store;
    private readonly string _mySid;
    private ServiceDirectory? _services;
    private readonly ListBox _list;
    private readonly ListBox _poles;
    private readonly Action<IWin32Window>? _recover;

    /// <param name="recover">« Récupérer des fichiers… » (clé de récupération d'un responsable) ; absent dans les essais.</param>
    private readonly Algosafe.Core.Fleet.FleetDirectory? _fleet;

    /// <param name="fleet">Réglages du parc suivis par ce poste, montrés dans l'arborescence des rôles (installateurs).</param>
    public ServicesForm(string path, IdentityStore store, string mySid, Action<IWin32Window>? recover = null, Algosafe.Core.Fleet.FleetDirectory? fleet = null)
        : base(T("Algosafe — services et responsables", "Algosafe — departments and managers"), new Size(860, 560))
    {
        _path = path;
        _store = store;
        _mySid = mySid;
        _recover = recover;
        _fleet = fleet;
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
    private static string ProvisionalTag(RecoveryPublicKey k) => IsProvisional(k) ? T(" (provisoire)", " (provisional)") : "";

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
            ShowEmptyList(width);
            return;
        }

        var general = Stack([.. GeneralCards(l, width)]);
        AddSection(new Section("general", Theme.Icon.Home, T("Général", "General"), T("Services et responsables", "Departments and managers"), () => general)
        {
            Subtitle = T("Liste signée par le responsable des services ; chaque poste la vérifie.", "List signed by the departments manager; every PC verifies it."),
        });

        AddRoleSections(l);
        AddNavAction(Theme.Icon.Key, T("Créer ma clé de récupération…", "Create my recovery key…"), () => RecoveryKeyDialog.Run(this, People.Name(_mySid)), bottom: true);
        if (_recover is not null) AddNavAction(Theme.Icon.Folder, T("Récupérer des fichiers…", "Recover files…"), () => _recover(this), bottom: true);
        NavFooter = (l.Organisation is { } org ? org + " · " : "") + T($"Version {l.Sequence} de la liste", $"List version {l.Sequence}");
        Select(keep);
    }

    /// <summary>Aucune liste à cet emplacement : copie gardée par ce poste, création, emplacement.</summary>
    private void ShowEmptyList(int width)
    {
        var emptyCards = new List<Control>();
        if (SavedLists() is { Count: > 0 } saved)
        {
            var card = Theme.Card(T("Liste des services gardée par ce poste", "Department list kept by this PC"), width + S(28),
                Theme.Label(T("Il n'y a plus de liste des services à cet emplacement, mais ce poste garde une copie complète d'une liste qu'il a déjà vérifiée. " +
                              "La remettre rend les mêmes pôles, services, responsables et clés de récupération, avec la même empreinte : les autres postes la reconnaissent sans rien ressaisir.",
                              "There is no department list at this location any more, but this PC keeps a full copy of a list it has already verified. " +
                              "Putting it back restores the same poles, departments, managers and recovery keys, with the same fingerprint: the other PCs recognise it without re-entering anything."), maxWidth: width));
            // La liste que ce poste a vue à cet emplacement passe en premier ; une autre liste ne peut pas y être remise
            // (0.50.2 : la plus récente, une liste d'essai, avait été remise à la place de la vraie).
            var here = ServiceDirectory.PinName(_path);
            foreach (var copy in saved.OrderByDescending(s => ChainCopies.Fits(PinStore.Default(), s.Chain, here)).Take(3))
            {
                var c = copy.Latest;
                var fits = ChainCopies.Fits(PinStore.Default(), copy.Chain, here);
                card.Controls.Add(Theme.Label(T($"Version {c.Sequence} du {c.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm} — responsable des services : {People.Name(c.PoleSid)} — {c.PoleList.Count} pôle(s), {c.Services.Count} service(s) : {string.Join(", ", c.Services.Select(s => s.Name).Take(6))}",
                                                $"Version {c.Sequence} of {c.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm} — departments manager: {People.Name(c.PoleSid)} — {c.PoleList.Count} pole(s), {c.Services.Count} department(s): {string.Join(", ", c.Services.Select(s => s.Name).Take(6))}"), font: Theme.Bold, maxWidth: width));
                if (fits > 0)
                    card.Controls.Add(Theme.Label(T("C'est la liste que ce poste a vue à cet emplacement.", "This is the list this PC saw at this location."), Theme.Muted, maxWidth: width));
                else if (fits < 0)
                    card.Controls.Add(Theme.Label(T("Ce n'est PAS la liste qui était à cet emplacement : elle ne peut être remise qu'ailleurs.", "This is NOT the list that was at this location: it can only be put back elsewhere."), Theme.Muted, maxWidth: width));
                var elsewhere = Theme.Button(T("Remettre ailleurs…", "Put it back elsewhere…"), () => { if (ChooseLocation() is { } p) Restore(copy, p); });
                card.Controls.Add(fits < 0 ? Theme.Row(elsewhere)
                                           : Theme.Row(Theme.Button(T("Remettre la liste ici", "Put the list back here"), () => Restore(copy, _path), primary: true), elsewhere));
            }
            emptyCards.Add(card);
        }
        emptyCards.Add(Theme.Card(T("Aucune liste des services sur ce partage", "No department list on this share"), width + S(28),
            Theme.Label(T("La liste des services dit qui peut récupérer les dossiers de chaque service : le responsable du service et le responsable des services. " +
                          "Sans elle, chaque créateur de dossier donne lui-même les clés de récupération, et seuls les dossiers personnels sont simples à créer.",
                          "The department list says who can recover each department's folders: the department manager and the departments manager. " +
                          "Without it, each folder creator gives the recovery keys themselves, and only personal folders are simple to create."), Theme.Muted, maxWidth: width),
            Theme.Label(T("La personne qui la crée devient responsable des services. Il lui faut d'abord sa clé de récupération (bouton en bas à gauche).",
                          "The person who creates it becomes the departments manager. They first need their recovery key (button at the bottom left)."), maxWidth: width),
            Theme.Label(T("Vous pouvez aussi la créer à titre provisoire, pour démarrer avec vos propres services, puis transmettre ce rôle plus tard à la personne prévue : l'empreinte de la liste ne changera pas.",
                          "You can also create it provisionally, to start with your own departments, then hand this role over later to the intended person: the list fingerprint will not change."), Theme.Muted, maxWidth: width),
            Theme.Row(Theme.Button(T("Créer la liste des services…", "Create the department list…"), Create, primary: true))));
        emptyCards.Add(LocationCard(width));
        var intro = Stack([.. emptyCards]);
        AddSection(new Section("general", Theme.Icon.Home, T("Général", "General"), T("Services et responsables", "Departments and managers"), () => intro));
        AddNavAction(Theme.Icon.Key, T("Créer ma clé de récupération…", "Create my recovery key…"), () => RecoveryKeyDialog.Run(this, People.Name(_mySid)), bottom: true);
        if (_recover is not null) AddNavAction(Theme.Icon.Folder, T("Récupérer des fichiers…", "Recover files…"), () => _recover(this), bottom: true);
        Select(0);
    }

    /// <summary>Cartes de la section « Général » : organisation, rôle, responsable des services, dernier recours, empreinte, version.</summary>
    private List<Control> GeneralCards(ServiceListRecord l, int width)
    {
        var myRoles = new List<string>();
        if (IsPole) myRoles.Add(T("responsable des services", "departments manager"));
        foreach (var po in l.PolesManagedBy(_mySid)) myRoles.Add(T($"responsable du pôle « {po.Name} »", $"manager of the \"{po.Name}\" pole"));
        foreach (var s in l.Services.Where(s => s.CadreSid == _mySid)) myRoles.Add(T($"responsable du service « {s.Name} »", $"manager of the \"{s.Name}\" department"));
        foreach (var s in l.Services.Where(s => s.Members.Contains(_mySid))) myRoles.Add(T($"membre du service « {s.Name} »", $"member of the \"{s.Name}\" department"));
        var fp = new TextBox { ReadOnly = true, Width = width, Font = new Font(FontFamily.GenericMonospace, 10f), BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Background,
            Text = FleetFingerprintDialog.Format(Convert.ToHexString(_services!.Versions[0].Hash())) };
        var orgCard = Theme.Card(T("Organisation", "Organisation"), width + S(28),
            Theme.Label(l.Organisation ?? T("Sans nom", "Unnamed"), font: Theme.Bold, maxWidth: width),
            Theme.Label(T("Nom donné par le responsable des services, signé avec la liste : il distingue les organisations (hôpital, groupement…) dans les fenêtres de chaque poste.",
                          "Name given by the departments manager, signed with the list: it tells organisations (hospital, group…) apart in every PC's windows."), Theme.Muted, maxWidth: width));
        if (IsPole) orgCard.Controls.Add(Theme.Row(Theme.Button(l.Organisation is null ? T("Nommer l'organisation…", "Name the organisation…") : T("Renommer…", "Rename…"), NameOrganisation)));
        orgCard.Controls.Add(Theme.Label(l.DomainOnly is { } rule
            ? T($"Comptes du domaine seulement ({rule.DomainSid}) depuis le {rule.Since.LocalDateTime:dd/MM/yyyy} : les comptes locaux, ceux d'un autre domaine et les personnes sans domaine ne peuvent pas être ajoutés aux dossiers des services ; ceux qui y étaient ont été retirés le {rule.RemovalDate.LocalDateTime:dd/MM/yyyy}.",
                $"Domain accounts only ({rule.DomainSid}) since {rule.Since.LocalDateTime:yyyy-MM-dd}: local accounts, accounts of another domain and people without a domain cannot be added to the departments' folders; those who were there are removed on {rule.RemovalDate.LocalDateTime:yyyy-MM-dd}.")
            : T("Tous les comptes peuvent être ajoutés aux dossiers des services, y compris les personnes sans domaine (selon les réglages du parc).",
                "Any account can be added to the departments' folders, people without a domain included (depending on the fleet settings)."), Theme.Muted, maxWidth: width));
        if (IsPole) orgCard.Controls.Add(Theme.Row(Theme.Button(l.DomainOnly is null ? T("Comptes du domaine seulement…", "Domain accounts only…") : T("Autoriser tous les comptes…", "Allow all accounts…"), DomainOnly)));
        var cards = new List<Control>
        {
            orgCard,
            Theme.Card(T("Votre rôle", "Your role"), width + S(28), Theme.Label(myRoles.Count == 0 ? T("Aucun rôle dans la liste des services.", "No role in the department list.") : Capitalize(string.Join(", ", myRoles)) + ".", maxWidth: width),
                Theme.Label(ToAssign(l) is { Count: > 0 } todo
                    ? T($"À attribuer plus tard (clé provisoire) : {string.Join(", ", todo)}. « Changer de responsable… » le moment venu.", $"To assign later (provisional key): {string.Join(", ", todo)}. \"Change manager…\" when the time comes.")
                    : "", Theme.Warning, maxWidth: width)),
            Theme.Card(T("Responsable des services", "Departments manager"), width + S(28),
                Theme.Label(People.Name(l.PoleSid) + (IsPole ? T(" (vous)", " (you)") : "") + ProvisionalTag(l.PoleRecovery), font: Theme.Bold, maxWidth: width),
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
            cards[2].Controls.Add(Theme.Row(Theme.Button(T("Transmettre le rôle de responsable des services…", "Hand over the departments manager role…"), HandOver)));
        if (SafeProposal() is { } p)
            cards.Insert(1, Theme.Card(T("En attente d'une seconde signature", "Waiting for a second signature"), width + S(28),
                Theme.Label(T($"{p.Change}, signée par {string.Join(", ", p.Signatures.Select(x => People.Name(x.Sid)))}. Un autre responsable de service la contresigne avec « algosafe services pole ».",
                              $"{p.Change}, signed by {string.Join(", ", p.Signatures.Select(x => People.Name(x.Sid)))}. Another department manager countersigns it with \"algosafe services pole\"."), Theme.Warning, maxWidth: width)));
        return cards;
    }

    /// <summary>Sections « Organisation », « Pôles » et « Services ».</summary>
    private void AddRoleSections(ServiceListRecord l)
    {
        AddSection(new Section("organisation", Theme.Icon.Fleet, T("Organisation", "Organisation"), T("Organisation des rôles", "Organisation of roles"), () => OrganisationView(l))
        {
            Fill = true, Dynamic = true,
            Subtitle = T("Qui est responsable de quoi, avec l'état de chaque rôle. Cliquez sur un élément pour son détail ; double-clic sur un service : ses membres.",
                         "Who is responsible for what, with the state of each role. Click an item for its details; double-click a department: its members."),
            Actions = () => [Theme.Button(T("Changer de responsable…", "Change manager…"), ChangeFromTree), Theme.Button(T("Membres…", "Members…"), MembersFromTree)],
        });

        _poles.Items.Clear();
        foreach (var po in l.PoleList.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            _poles.Items.Add(T($"{po.Name} — responsable : {People.Name(po.CadreSid)}{ProvisionalTag(po.CadreRecovery)} — {l.Services.Count(s => s.Pole == po.Name)} service(s)", $"{po.Name} — manager: {People.Name(po.CadreSid)}{ProvisionalTag(po.CadreRecovery)} — {l.Services.Count(s => s.Pole == po.Name)} department(s)"));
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
                ? T($"{s.Name} — responsable : {People.Name(s.CadreSid)}{ProvisionalTag(s.CadreRecovery)} — {s.Members.Count} membre(s)", $"{s.Name} — manager: {People.Name(s.CadreSid)}{ProvisionalTag(s.CadreRecovery)} — {s.Members.Count} member(s)")
                : T($"{s.Name} (pôle {s.Pole}) — responsable : {People.Name(s.CadreSid)}{ProvisionalTag(s.CadreRecovery)} — {s.Members.Count} membre(s)", $"{s.Name} ({s.Pole} pole) — manager: {People.Name(s.CadreSid)}{ProvisionalTag(s.CadreRecovery)} — {s.Members.Count} member(s)"));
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
            using var key = OpenMine(protector);
            var created = ServiceDirectory.Create(_path, ServiceRules.Create(key, protector.CurrentUserSid, dlg.PoleRecovery!, dlg.LastResortKey, dlg.Organisation));
            PinStore.Default().SetNamed(ServiceDirectory.PinName(_path), created.Versions[0].Hash());
            Program.Log($"[Services] Liste des services créée dans {_path}.");
        }, "general");
    }

    /// <summary>
    /// Ma clé de signature. Si l'annuaire a été supprimé (ou n'existe pas à cet emplacement), la fiche que ce poste garde est
    /// remise d'abord (0.20.0) : c'est la clé que la liste connaît. Sinon elle est créée (première liste).
    /// </summary>
    private Algosafe.Core.Signing.SigningKey OpenMine(IMemberKeyProtector protector)
    {
        var (_, restored) = _store.CreateOrRestore(protector);
        if (restored) Program.Log($"[Services] Fiche d'identité de ce compte remise dans {_store.Directory} (copie du poste).");
        return _store.OpenOwn(protector);
    }

    // ---------- Arborescence des rôles (0.20.0) ----------

    /// <summary>Élément de l'arborescence : ce qu'il désigne (pour les boutons) et son détail.</summary>
    internal sealed record RoleNode(string Kind, string? Name, string Details);

    private TreeView? _tree;

    /// <summary>État d'une clé de signature inscrite dans la liste, comparée à la fiche de l'annuaire.</summary>
    internal enum KeyState { Matches, NoRecord, Differs }

    internal static KeyState SigningKeyState(IdentityStore store, string sid, byte[] listed)
    {
        try
        {
            if (store.Find(sid) is not { } record) return KeyState.NoRecord;
            return record.PublicKey.AsSpan().SequenceEqual(listed) ? KeyState.Matches : KeyState.Differs;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException) { return KeyState.NoRecord; }
    }

    /// <summary>Courts états d'un titulaire de rôle, affichés dans l'arborescence.</summary>
    private List<string> States(string sid, byte[] signingKey, RecoveryPublicKey recovery)
    {
        var states = new List<string>();
        if (sid == _mySid) states.Add(T("vous", "you"));
        if (IsProvisional(recovery)) states.Add(T("provisoire", "provisional"));
        states.Add(SigningKeyState(_store, sid, signingKey) switch
        {
            KeyState.Matches => T("clé de signature conforme", "signing key matches"),
            KeyState.Differs => T("clé de signature différente de l'annuaire", "signing key differs from the directory"),
            _ => T("pas de fiche dans l'annuaire", "no record in the directory"),
        });
        return states;
    }

    private string HolderDetails(string role, string sid, byte[] signingKey, RecoveryPublicKey recovery, string duties)
    {
        var lines = new List<string>
        {
            role,
            "",
            T($"Titulaire : {People.Name(sid)}{(sid == _mySid ? " (vous)" : "")}", $"Holder: {People.Name(sid)}{(sid == _mySid ? " (you)" : "")}"),
            T($"Compte : {sid}", $"Account: {sid}"),
            T($"Empreinte de signature : {FolderAccess.Fingerprint(signingKey)}", $"Signing fingerprint: {FolderAccess.Fingerprint(signingKey)}"),
            T("(vérifiée de vive voix à sa désignation)", "(checked aloud when appointed)"),
            T($"Clé de récupération : « {recovery.Label} »", $"Recovery key: \"{recovery.Label}\""),
            IsProvisional(recovery)
                ? T("Statut : PROVISOIRE. Le moment venu : « Changer de responsable… », puis détruire la clé provisoire (fichier .prive.json et code papier).",
                    "Status: PROVISIONAL. When the time comes: \"Change manager…\", then destroy the provisional key (.prive.json file and paper code).")
                : T("Statut : définitif.", "Status: permanent."),
        };
        lines.Add(SigningKeyState(_store, sid, signingKey) switch
        {
            KeyState.Matches => T("Annuaire : la fiche de cette personne porte bien cette clé ; elle peut signer avec ce rôle.",
                                  "Directory: this person's record carries this key; they can sign with this role."),
            KeyState.Differs => T("Annuaire : la fiche de cette personne porte une AUTRE clé (annuaire supprimé puis recréé ?). Elle ne peut plus signer avec ce rôle : " +
                                  "il faut la redésigner (« Changer de responsable… ») avec l'empreinte de sa nouvelle clé.",
                                  "Directory: this person's record carries ANOTHER key (directory deleted then recreated?). They can no longer sign with this role: " +
                                  "appoint them again (\"Change manager…\") with their new key's fingerprint."),
            _ => T("Annuaire : aucune fiche pour cette personne à cet emplacement. Son agent la remettra (copie de son poste) à sa prochaine signature.",
                   "Directory: no record for this person at this location. Their agent will put it back (copy from their PC) at their next signature."),
        });
        lines.Add("");
        lines.Add(duties);
        return string.Join(Environment.NewLine, lines);
    }

    private static TreeNode Node(string text, RoleNode tag, Color? color = null, bool bold = false)
    {
        var n = new TreeNode(text) { Tag = tag, ToolTipText = tag.Details };
        if (color is { } c) n.ForeColor = c;
        if (bold) n.NodeFont = Theme.Bold;
        return n;
    }

    private Color? ColorOf(string sid, byte[] signingKey, RecoveryPublicKey recovery) =>
        SigningKeyState(_store, sid, signingKey) == KeyState.Differs ? Theme.Danger : IsProvisional(recovery) ? Theme.Warning : null;

    /// <summary>Arbre des rôles : responsable des services → pôles → services → responsable et membres, avec un panneau de détail.</summary>
    internal TreeNode BuildTree(ServiceListRecord l)
    {
        string Line(string head, List<string> states) => states.Count == 0 ? head : $"{head}  [{string.Join(", ", states)}]";
        var poleStates = States(l.PoleSid, l.PoleSigningKey, l.PoleRecovery);
        var root = Node(Line((l.Organisation is { } org ? org + " — " : "") + T($"Responsable des services : {People.Name(l.PoleSid)}", $"Departments manager: {People.Name(l.PoleSid)}"), poleStates),
            new RoleNode("pole", null, HolderDetails(T("Responsable des services", "Departments manager"), l.PoleSid, l.PoleSigningKey, l.PoleRecovery,
                T($"Crée les pôles et désigne leurs responsables, ajoute des services, transmet son rôle. Récupère les dossiers des services sans pôle. " +
                  $"Liste : version {l.Sequence} du {l.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}, {l.PoleList.Count} pôle(s), {l.Services.Count} service(s).",
                  $"Creates poles and appoints their managers, adds departments, hands over the role. Recovers the folders of departments without a pole. " +
                  $"List: version {l.Sequence} of {l.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm}, {l.PoleList.Count} pole(s), {l.Services.Count} department(s)."))),
            ColorOf(l.PoleSid, l.PoleSigningKey, l.PoleRecovery), bold: true);

        root.Nodes.Add(l.LastResort is { } lr
            ? Node(T($"Clé de dernier recours : « {lr.Label} »", $"Last-resort key: \"{lr.Label}\""), new RoleNode("lastresort", null,
                T($"Clé de dernier recours « {lr.Label} »\n\nDétenue par la direction ; ouvre aussi les dossiers personnels, sur demande de la direction. Chaque usage est signalé à la personne concernée.",
                  $"Last-resort key \"{lr.Label}\"\n\nHeld by management; also opens personal folders, at management's request. Each use is reported to the person concerned.").Replace("\n", Environment.NewLine)))
            : Node(T("Clé de dernier recours : pas encore créée (facultative)", "Last-resort key: not created yet (optional)"), new RoleNode("lastresort", null,
                T("Pas de clé de dernier recours. Le responsable des services peut la créer (section Général).", "No last-resort key. The departments manager can create it (General section).")), Theme.Muted));

        TreeNode ServiceNode(ServiceEntry s)
        {
            var st = States(s.CadreSid, s.CadreSigningKey, s.CadreRecovery);
            var pole = l.PoleOf(s);
            var recoverers = pole is null ? T("le responsable des services", "the departments manager") : T($"le responsable du pôle « {pole.Name} »", $"the manager of the \"{pole.Name}\" pole");
            var sn = Node(Line(T($"Service « {s.Name} » — responsable : {People.Name(s.CadreSid)}", $"Department \"{s.Name}\" — manager: {People.Name(s.CadreSid)}"), st),
                new RoleNode("service", s.Name, HolderDetails(T($"Responsable du service « {s.Name} »", $"Manager of the \"{s.Name}\" department"), s.CadreSid, s.CadreSigningKey, s.CadreRecovery,
                    T($"Gère les membres du service. Ses dossiers sont récupérables par ce responsable, par {recoverers}" + (l.LastResort is null ? "." : " et par la clé de dernier recours.") +
                      $" {s.Members.Count} membre(s), dont {s.SharedMembers?.Count ?? 0} identifiant(s) partagé(s) ; réglages imposés à {s.MemberSettings?.Count ?? 0} membre(s).",
                      $"Manages the department's members. Its folders are recoverable by this manager, by {recoverers}" + (l.LastResort is null ? "." : " and by the last-resort key.") +
                      $" {s.Members.Count} member(s), including {s.SharedMembers?.Count ?? 0} shared account(s); settings imposed on {s.MemberSettings?.Count ?? 0} member(s)."))),
                ColorOf(s.CadreSid, s.CadreSigningKey, s.CadreRecovery));
            foreach (var m in s.Members.OrderBy(People.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var tags = new List<string>();
                if (m == _mySid) tags.Add(T("vous", "you"));
                if (s.IsShared(m)) tags.Add(T("identifiant partagé", "shared account"));
                if (s.MemberSettings?.Any(x => x.Sid == m) == true) tags.Add(T("réglages imposés", "imposed settings"));
                sn.Nodes.Add(Node(Line(T($"Membre : {People.Name(m)}", $"Member: {People.Name(m)}"), tags), new RoleNode("member", s.Name,
                    T($"Membre du service « {s.Name} » : {People.Name(m)} ({m}).\n\nÊtre membre ne donne accès à aucun dossier : cela choisit le service proposé à la création d'un dossier.",
                      $"Member of the \"{s.Name}\" department: {People.Name(m)} ({m}).\n\nBeing a member gives access to no folder: it sets the department suggested when creating a folder.").Replace("\n", Environment.NewLine)), Theme.Muted));
            }
            return sn;
        }

        foreach (var po in l.PoleList.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var st = States(po.CadreSid, po.CadreSigningKey, po.CadreRecovery);
            var services = l.Services.Where(s => s.Pole == po.Name).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var pn = Node(Line(T($"Pôle « {po.Name} » — responsable : {People.Name(po.CadreSid)}", $"Pole \"{po.Name}\" — manager: {People.Name(po.CadreSid)}"), st),
                new RoleNode("polegroup", po.Name, HolderDetails(T($"Responsable du pôle « {po.Name} »", $"Manager of the \"{po.Name}\" pole"), po.CadreSid, po.CadreSigningKey, po.CadreRecovery,
                    T($"Ajoute des services à son pôle, change leurs responsables et leurs membres, et récupère leurs dossiers. {services.Count} service(s).",
                      $"Adds departments to the pole, changes their managers and members, and recovers their folders. {services.Count} department(s)."))),
                ColorOf(po.CadreSid, po.CadreSigningKey, po.CadreRecovery), bold: true);
            foreach (var s in services) pn.Nodes.Add(ServiceNode(s));
            root.Nodes.Add(pn);
        }
        var loose = l.Services.Where(s => l.PoleOf(s) is null).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (loose.Count > 0)
        {
            var group = Node(T($"Services sans pôle ({loose.Count})", $"Departments without a pole ({loose.Count})"), new RoleNode("group", null,
                T("Services rattachés directement au responsable des services : il récupère leurs dossiers.", "Departments directly under the departments manager: they recover their folders.")), Theme.Muted, bold: true);
            foreach (var s in loose) group.Nodes.Add(ServiceNode(s));
            root.Nodes.Add(group);
        }
        return root;
    }

    /// <summary>Branche « Parc » : installateurs des réglages du parc (rôle à part, sans accès aux dossiers).</summary>
    internal TreeNode BuildFleetTree(Algosafe.Core.Fleet.FleetDirectory? fleet)
    {
        if (fleet is null)
            return Node(T("Parc : aucun réglage du parc suivi par ce poste", "Fleet: no fleet settings followed by this PC"), new RoleNode("fleet", null,
                T("Ce poste ne suit pas de réglages du parc. Un installateur peut les créer (« Devenir installateur du parc… ») ou les faire épingler (« Réglages… » > « Organisation »).",
                  "This PC follows no fleet settings. An installer can create them (\"Become the fleet installer…\") or have them pinned (\"Settings…\" > \"Organisation\").")), Theme.Muted, bold: true);
        var f = fleet.Current;
        var root = Node(T($"Parc : {f.Installers.Count} installateur(s)", $"Fleet: {f.Installers.Count} installer(s)"), new RoleNode("fleet", null,
            T($"Réglages du parc ({fleet.Path})\n\nVersion {f.Sequence} du {f.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}. Empreinte : {FleetFingerprintDialog.Format(fleet.Fingerprint)}\n" +
              $"{f.Exceptions.Count} groupe(s) d'exceptions, réglages individuels pour {f.PeopleList.Count} personne(s).\n\n" +
              "Les installateurs règlent le comportement des agents et valident les mises à jour ; ils n'ont accès à aucun dossier.",
              $"Fleet settings ({fleet.Path})\n\nVersion {f.Sequence} of {f.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm}. Fingerprint: {FleetFingerprintDialog.Format(fleet.Fingerprint)}\n" +
              $"{f.Exceptions.Count} exception group(s), individual settings for {f.PeopleList.Count} person(s).\n\n" +
              "Installers configure the agents and approve updates; they have access to no folder.").Replace("\n", Environment.NewLine)), bold: true);
        foreach (var i in f.Installers.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var state = SigningKeyState(_store, i.Sid, i.SigningKey);
            var tags = new List<string>();
            if (i.Sid == _mySid) tags.Add(T("vous", "you"));
            tags.Add(state switch
            {
                KeyState.Matches => T("clé de signature conforme", "signing key matches"),
                KeyState.Differs => T("clé de signature différente de l'annuaire", "signing key differs from the directory"),
                _ => T("pas de fiche dans l'annuaire", "no record in the directory"),
            });
            var details = T($"Installateur : {i.Name} ({i.Sid})\nEmpreinte de signature : {FolderAccess.Fingerprint(i.SigningKey)}\n\n", $"Installer: {i.Name} ({i.Sid})\nSigning fingerprint: {FolderAccess.Fingerprint(i.SigningKey)}\n\n")
                + (state == KeyState.Differs
                    ? T("La fiche de l'annuaire porte une AUTRE clé : cet installateur ne peut plus signer les réglages. Un autre installateur doit le retirer puis le rajouter avec sa nouvelle empreinte.",
                        "The directory record carries ANOTHER key: this installer can no longer sign the settings. Another installer must remove and add them again with their new fingerprint.")
                    : T("Règle les agents, gère les exceptions et valide les mises à jour (« Gérer le parc… »).", "Configures agents, manages exceptions and approves updates (\"Manage the fleet…\")."));
            root.Nodes.Add(Node($"{T("Installateur", "Installer")} : {i.Name}  [{string.Join(", ", tags)}]", new RoleNode("installer", i.Sid, details.Replace("\n", Environment.NewLine)),
                state == KeyState.Differs ? Theme.Danger : null));
        }
        return root;
    }

    private Control OrganisationView(ServiceListRecord l)
    {
        var tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = false, FullRowSelect = true, Font = Theme.Body,
                                  BorderStyle = BorderStyle.None, ItemHeight = S(24), Indent = S(20) };
        var details = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                                    BackColor = Theme.Background, Font = Theme.Body };
        tree.Nodes.Add(BuildTree(l));
        tree.Nodes.Add(BuildFleetTree(_fleet));
        tree.ExpandAll();
        tree.AfterSelect += (_, e) => details.Text = (e.Node?.Tag as RoleNode)?.Details ?? "";
        tree.NodeMouseDoubleClick += (_, e) => { tree.SelectedNode = e.Node; if ((e.Node?.Tag as RoleNode)?.Kind is "service" or "member") MembersFromTree(); };
        tree.SelectedNode = tree.Nodes[0];
        _tree = tree;
        var legend = new Label { Dock = DockStyle.Bottom, AutoSize = true, ForeColor = Theme.Muted, Padding = new Padding(0, S(6), 0, 0), MaximumSize = new Size(S(820), 0),
            Text = T("Orange : rôle provisoire (à transmettre). Rouge : la clé de signature inscrite dans la liste n'est plus celle de l'annuaire. Gris : membres, sans droit sur les dossiers.",
                     "Orange: provisional role (to hand over). Red: the signing key in the list is no longer the one in the directory. Grey: members, with no right on folders.") };
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        details.Margin = new Padding(S(10), 0, 0, 0);
        split.Controls.Add(tree, 0, 0);
        split.Controls.Add(details, 1, 0);
        var panel = new Panel { Dock = DockStyle.Fill };
        panel.Controls.Add(split);
        panel.Controls.Add(legend);
        return panel;
    }

    private RoleNode? TreeSelection => _tree?.SelectedNode?.Tag as RoleNode;
}
