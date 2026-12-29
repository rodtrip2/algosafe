using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// « Gérer le parc… » (installateurs seulement) : réglages imposés à tous les agents, exceptions par personne,
/// installateurs, postes et autres parcs repérés, rattachement. Chaque modification est une nouvelle version signée de la
/// clé de l'installateur.
/// </summary>
internal sealed class FleetForm : SectionForm
{
    private readonly FleetDirectory _fleet;
    private readonly IdentityStore _store;
    private readonly SettingsEditor _settings = new(forException: false);
    private readonly ListBox _exceptions;
    private readonly ListBox _installers;
    private Label _status => Status;
    private readonly Label _version = Theme.Label("");
    private readonly Label _posts = Theme.Label("");
    private readonly Label _access = Theme.Label("");
    private readonly ListBox _others;
    private readonly List<(SeenFleet Fleet, FleetDirectory? Loaded)> _otherFleets = [];
    private readonly FleetSurvey _survey;
    private readonly AgentConfig _config;
    private readonly Section _exceptionsSection, _installersSection, _membersSection;
    private readonly ListBox _members;
    private readonly List<string> _memberSids = [];
    private readonly Label _memberDetail = Theme.Label("");
    private readonly Func<FleetRecord, (SigningKey Key, string Sid)> _openKey;
    private readonly Algosafe.Core.Services.ServiceListRecord? _services;
    private readonly ListBox _people;
    private readonly List<string> _peopleSids = [];

    /// <param name="openKey">Clé d'installateur enregistrée pour cette personne, cherchée dans tous les annuaires connus (0.36.5).</param>
    /// <param name="services">Liste des services épinglée (null : aucune), pour reconnaître les certificats des responsables.</param>
    public FleetForm(FleetDirectory fleet, IdentityStore store, FleetSurvey survey, AgentConfig config, Func<FleetRecord, (SigningKey Key, string Sid)> openKey,
        Algosafe.Core.Services.ServiceListRecord? services = null)
        : base(T("Algosafe — gérer le parc", "Algosafe — manage the fleet"), new Size(860, 560))
    {
        _openKey = openKey;
        _services = services;
        _people = Theme.List(S(30));
        _people.DoubleClick += (_, _) => CertifySelected();
        _config = config;
        _fleet = fleet;
        _store = store;
        _survey = survey;
        foreach (var s in Stores()) People.Learn(s);
        _exceptions = Theme.List(S(30));
        _installers = Theme.List(S(30));
        _others = Theme.List(S(30));
        _exceptions.DoubleClick += (_, _) => EditException(SelectedException);
        _members = Theme.List(S(30));
        _members.DoubleClick += (_, _) => EditMember(other: false);
        _members.SelectedIndexChanged += (_, _) => ShowMemberDetail();
        int width = S(520);

        // Général : version des réglages, empreinte à donner aux postes, programme d'installation.
        var fp = new TextBox { ReadOnly = true, Width = width, Font = new Font(FontFamily.GenericMonospace, 10f), Text = FleetFingerprintDialog.Format(fleet.Fingerprint), BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Background };
        var general = Stack(
            Theme.Card(T("Version des réglages", "Settings version"), width + S(28), _version),
            Theme.Card(T("Empreinte du parc", "Fleet fingerprint"), width + S(28),
                Theme.Label(T("À saisir sur chaque poste : à l'installation, dans « Réglages… » ou avec --parc-empreinte.", "To enter on each PC: at setup, in \"Settings…\" or with --parc-empreinte."), Theme.Muted, maxWidth: width),
                fp, Theme.Row(Theme.Link(T("Copier", "Copy"), () => { Clipboard.SetText(fp.Text); SetStatus(T("Empreinte copiée.", "Fingerprint copied.")); }))),
            Theme.Card(T("Installer des postes", "Install PCs"), width + S(28),
                Theme.Label(T("Un dossier prêt à l'emploi (partage ou clé USB) : l'agent et un script qui l'installe relié à ce parc.", "A ready-to-use folder (share or USB drive): the agent and a script that installs it linked to this fleet."), Theme.Muted, maxWidth: width),
                Theme.Row(Theme.Button(T("Créer le programme d'installation des postes…", "Create the installation program for the PCs…"), CreateInstallKit, primary: true))),
            LicenceCard(width));
        AddSection(new Section("general", Theme.Icon.Home, T("Général", "General"), T("Parc", "Fleet"), () => general));

        AddSection(new Section("settings", Theme.Icon.Settings, T("Réglages", "Settings"), T("Réglages pour tout le parc", "Settings for the whole fleet"), () => _settings)
        {
            Subtitle = T("« Libre » : chaque personne choisit dans ses réglages.", "\"Free\": each person chooses in their settings."),
            Actions = () => [Theme.Button(T("Enregistrer", "Save"), () =>
            {
                if (!ConfirmForOldAgents(_settings.Value, _fleet.Current.Settings)) return;
                Sign(T("Réglages enregistrés.", "Settings saved."), (r, k, sid) => FleetRules.SetSettings(r, _settings.Value, k, sid));
            }, primary: true)],
        });

        // Membres (0.17.0) : chaque personne, ses rôles, ses réglages effectifs et leur origine ; réglages individuels.
        var members = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, BackColor = Theme.Surface };
        members.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        members.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _members.Dock = DockStyle.Fill;
        members.Controls.Add(_members, 0, 0);
        members.Controls.Add(_memberDetail, 0, 1);
        members.SizeChanged += (_, _) => _memberDetail.MaximumSize = new Size(Math.Max(S(200), members.Width - S(10)), 0);
        _membersSection = new Section("members", Theme.Icon.Person, T("Membres", "Members"), T("Membres", "Members"), () => members)
        {
            Subtitle = T("Ordre d'application : responsables de service, parc, groupes, réglages individuels (le plus fort).", "Order of application: department managers, fleet, groups, individual settings (strongest)."), Fill = true,
            Actions = () => [Theme.Button(T("Réglages individuels…", "Individual settings…"), () => EditMember(other: false), primary: true), Theme.Button(T("Autre personne…", "Another person…"), () => EditMember(other: true))],
        };
        AddSection(_membersSection);

        _exceptionsSection = new Section("exceptions", Theme.Icon.People, T("Groupes", "Groups"), T("Groupes de personnes", "Groups of people"), () => _exceptions)
        {
            Subtitle = T("Remplacent les réglages du parc pour ces personnes (exceptions).", "Replace the fleet settings for these people (exceptions)."), Fill = true,
            Actions = () => [Theme.Button(T("Ajouter…", "Add…"), () => EditException(null), primary: true), Theme.Button(T("Modifier…", "Edit…"), () => EditException(SelectedException)), Theme.Button(T("Retirer", "Remove"), RemoveException)],
        };
        AddSection(_exceptionsSection);

        _installersSection = new Section("installers", Theme.Icon.Key, T("Installateurs", "Installers"), T("Installateurs", "Installers"), () => _installers)
        {
            Subtitle = T("Règlent le parc et valident les mises à jour. Ils n'ont accès à aucun dossier.", "They configure the fleet and approve updates. They have no access to any folder."), Fill = true,
            Actions = () => [Theme.Button(T("Ajouter…", "Add…"), AddInstaller, primary: true), Theme.Button(T("Retirer", "Remove"), RemoveInstaller)],
        };
        AddSection(_installersSection);

        // Identités (0.44.0) : personnes de l'annuaire, certifiées ou non. L'installateur note à l'installation de chaque poste
        // le code affiché par l'agent de la personne, puis les certifie ici en une fois, sans passer par un dossier.
        AddSection(new Section("identities", Theme.Icon.Key, T("Identités", "Identities"), T("Identités certifiées", "Certified identities"), () => _people)
        {
            Subtitle = T("Une personne certifiée est ajoutée aux dossiers du parc sans qu'on lui demande son empreinte. Code : celui affiché par son agent à l'installation (ou « Mon empreinte… »).",
                "A certified person is added to the fleet's folders without being asked for their fingerprint. Code: the one shown by their agent at setup (or \"My fingerprint…\")."), Fill = true,
            Actions = () => [Theme.Button(T("Certifier…", "Certify…"), CertifySelected, primary: true), Theme.Button(T("Autre personne…", "Another person…"), CertifyOther), Theme.Button(T("Actualiser", "Refresh"), ShowPeople)],
        });

        var posts = new TableLayoutPanel { ColumnCount = 1, RowCount = 5, BackColor = Theme.Surface };
        posts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        posts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        posts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        posts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        posts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        posts.Controls.Add(_posts, 0, 0);
        posts.Controls.Add(_access, 0, 1);
        posts.Controls.Add(Theme.Row(Theme.Button(T("Ouvrir l'annuaire à tous…", "Open the directory to everyone…"), OpenToEveryone),
            Theme.Button(T("Déplacer l'annuaire et le parc…", "Move the directory and the fleet…"), MoveElsewhere)), 0, 2);
        posts.Controls.Add(Theme.Label(T("Autres parcs repérés :", "Other fleets found:"), font: Theme.Section), 0, 3);
        _others.Dock = DockStyle.Fill;
        posts.Controls.Add(_others, 0, 4);
        posts.SizeChanged += (_, _) => _posts.MaximumSize = _access.MaximumSize = new Size(Math.Max(S(200), posts.Width - S(10)), 0);
        AddSection(new Section("posts", Theme.Icon.Devices, T("Postes et parcs", "PCs and fleets"), T("Postes et autres parcs", "PCs and other fleets"), () => posts)
        {
            Subtitle = T("D'après les fiches de présence des partages (indicatif).", "From the presence records on the shares (indicative)."), Fill = true,
            Actions = () => [Theme.Button(T("Reprendre ses installateurs et exceptions…", "Take over its installers and exceptions…"), ImportFrom), Theme.Button(T("Rattacher ce parc à un autre…", "Merge this fleet into another…"), MergeThis)],
        });

        Show(fleet.Current);
        ShowPeople();
        ShowAccess();
        Select(0);
    }

    /// <summary>Dossier du partage où sont les réglages du parc, l'annuaire et les fiches de présence.</summary>
    private string FleetParent => ShareLayout.Parent(_fleet.Path);

    /// <summary>Dossiers techniques à ouvrir à tous, avec celui où cet installateur dépose les mises à jour.</summary>
    private IReadOnlyList<string> SharedFolders => SharedDirectoryAccess.Folders(FleetParent, UpdateService.DirFor(_config));

    /// <summary>Chemin à partir du dossier du parc, ou chemin complet s'il est ailleurs.</summary>
    private string ShortName(string path)
    {
        var relative = Path.GetRelativePath(FleetParent, path);
        return relative.StartsWith("..", StringComparison.Ordinal) ? path : relative;
    }

    /// <summary>
    /// Annuaires où chercher les personnes : celui du premier dossier de l'installateur, puis celui du parc (0.52.0), où
    /// s'inscrivent les postes qui n'ont encore aucun dossier relié.
    /// </summary>
    private IEnumerable<IdentityStore> Stores()
    {
        yield return _store;
        var beside = FleetService.FleetIdentitiesPath(_fleet.Path)!;
        if (!FleetRules.SamePath(beside, _store.Directory)) yield return new IdentityStore(beside);
    }

    /// <summary>L'annuaire et les dossiers du parc sont-ils accessibles à tous les comptes ?</summary>
    private void ShowAccess()
    {
        var closed = SharedFolders.Where(p => SharedDirectoryAccess.StateOf(p) != SharedAccess.Open).Select(ShortName).ToList();
        _access.ForeColor = closed.Count == 0 ? Theme.Ok : Theme.Warning;
        _access.Text = closed.Count == 0
            ? T("Annuaire et dossiers du parc : accessibles à tous les utilisateurs.", "Directory and fleet folders: accessible to all users.")
            : T($"Peut-être pas accessibles à tous : {string.Join(", ", closed)}. Les postes des personnes qui n'y ont pas accès n'apparaissent pas ici.",
                $"Possibly not accessible to everyone: {string.Join(", ", closed)}. PCs of people without access do not appear here.");
    }

    /// <summary>Donne à tous les comptes l'accès à l'annuaire et aux dossiers techniques du parc, dans la limite des droits de l'installateur.</summary>
    private void OpenToEveryone()
    {
        var names = string.Join("\n", SharedFolders.Select(p => "• " + ShortName(p)));
        if (MessageBox.Show(this,
                T($"Donner accès à tous les utilisateurs du réseau à ces dossiers de {FleetParent} ?\n\n{names}\n\n" +
                  "Chacun pourra les lire (les mises à jour en lecture seule) et déposer sa propre fiche dans l'annuaire et dans la liste des postes, sans pouvoir modifier celles des autres. " +
                  "Les noms des personnes sans domaine et les identifiants des comptes inscrits seront visibles de tous. " +
                  "Les droits déjà en place sont gardés ; vos dossiers chiffrés ne sont pas modifiés.",
                  $"Give all network users access to these folders in {FleetParent}?\n\n{names}\n\n" +
                  "Everyone will be able to read them (updates are read-only) and to add their own record to the directory and to the list of PCs, without being able to change other people's. " +
                  "The names of no-domain people and the identifiers of registered accounts will be visible to everyone. " +
                  "Existing permissions are kept; your encrypted folders are not changed."),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var results = WorkProgressForm.Run(this, T("Modification des droits", "Changing the permissions"), null,
            _ => SharedDirectoryAccess.Open(FleetParent, UpdateService.DirFor(_config)), quick: true);
        foreach (var r in results) Program.Log($"[Parc] Accès à tous, {r.Path} : {r.State}" + (r.Error is null ? "" : $" ({r.Error})"));
        ShowAccess();
        var failed = results.Where(r => r.State != SharedAccess.Open).ToList();
        if (failed.Count == 0)
        {
            SetStatus(T("Annuaire ouvert à tous. Les postes installés apparaîtront dans l'heure, ou à leur prochain démarrage.", "Directory open to everyone. Installed PCs will appear within the hour, or the next time they start."));
            return;
        }
        SetStatus(T("Certains droits n'ont pas pu être modifiés.", "Some permissions could not be changed."), error: true);
        if (MessageBox.Show(this,
                T("Votre compte n'a pas pu ouvrir ces dossiers :\n\n", "Your account could not open these folders:\n\n")
                + string.Join("\n", failed.Select(r => $"• {ShortName(r.Path)} : {r.Error ?? T("dossier absent", "folder missing")}"))
                + T("\n\nSeul leur propriétaire (la personne dont le poste les a créés) ou l'administrateur du serveur peut le faire. Copier les commandes à lui transmettre ?",
                    "\n\nOnly their owner (the person whose PC created them) or the server administrator can do it. Copy the commands to send them?"),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            Clipboard.SetText(SharedDirectoryAccess.Commands(failed.Select(r => r.Path)));
    }

    /// <summary>
    /// Copie l'annuaire, le parc et ce qui est à côté dans un autre dossier du réseau, et laisse un renvoi signé que les postes
    /// suivent seuls (0.54.0). Rien n'est supprimé à l'ancien endroit.
    /// </summary>
    private void MoveElsewhere()
    {
        using var pick = new FolderBrowserDialog
        {
            Description = T("Où déplacer l'annuaire et le parc ? Choisissez un dossier du réseau accessible à tous.", "Where to move the directory and the fleet? Choose a network folder accessible to everyone."),
            UseDescriptionForTitle = true, ShowNewFolderButton = true, InitialDirectory = FleetParent,
        };
        if (pick.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            // Les autres postes doivent pouvoir suivre le même chemin : ni lettre de lecteur, ni dossier de ce PC.
            var to = InstallKitDialog.UncPath(pick.SelectedPath).TrimEnd('\\');
            if (!to.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidOperationException(T("Choisissez un dossier du réseau (\\\\serveur\\partage\\…) : les autres postes n'ont pas accès à un dossier de cet ordinateur.", "Choose a network folder (\\\\server\\share\\…): other PCs cannot reach a folder on this computer."));
            FleetMove.Check(_fleet, to);
            var from = FleetParent;
            var names = string.Join("\n", FleetMove.Folders(from).Select(n => "• " + n));
            int old = FleetService.OlderThan(_survey, FleetMove.MinVersion);
            var warnings = (old == 0 ? "" : T($"\n\nAttention : {old} poste(s) ont une version antérieure à la {FleetMove.MinVersion} et ne suivront pas. Ils garderont l'ancien emplacement, sans vos nouveaux réglages ni les prochaines mises à jour. Mettez-les à jour avant de déplacer.",
                    $"\n\nWarning: {old} PC(s) have a version older than {FleetMove.MinVersion} and will not follow. They will keep the old location, without your new settings or the next updates. Update them before moving."))
                + (FleetRules.SamePath(_store.Directory, FleetService.FleetIdentitiesPath(_fleet.Path)!) ? "" : T($"\n\nVotre premier dossier utilise un autre annuaire ({_store.Directory}), qui ne sera pas déplacé.", $"\n\nYour first folder uses another directory ({_store.Directory}), which will not be moved."));
            if (MessageBox.Show(this,
                    T($"Déplacer ces dossiers ?\n\nDe : {from}\nVers : {to}\n\n{names}\n\n" +
                      "Ils sont copiés, la copie est vérifiée et ouverte à tous les utilisateurs du réseau, puis chaque poste passe seul au nouvel emplacement, dans l'heure ou à son prochain démarrage. " +
                      "Vos dossiers chiffrés ne bougent pas. Rien n'est supprimé à l'ancien emplacement : gardez-le jusqu'à ce que tous les postes soient passés.",
                      $"Move these folders?\n\nFrom: {from}\nTo: {to}\n\n{names}\n\n" +
                      "They are copied, the copy is checked and opened to all network users, then each PC switches to the new location by itself, within the hour or the next time it starts. " +
                      "Your encrypted folders do not move. Nothing is deleted at the old location: keep it until all PCs have switched.") + warnings,
                    "Algosafe", MessageBoxButtons.YesNo, old == 0 ? MessageBoxIcon.Question : MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            var (installerKey, sid) = _openKey(_fleet.Current);
            using var key = installerKey;
            SetStatus(T("Copie et vérification en cours…", "Copying and checking…"));
            var problems = new List<string>();
            WorkProgressForm.Run(this, T("Déplacement de l'annuaire et du parc", "Moving the directory and the fleet"),
                T("Les fichiers sont copiés puis vérifiés. Rien n'est supprimé à l'ancien emplacement.", "The files are copied then checked. Nothing is deleted at the old location."), f =>
            {
                int copied = 0;
                FleetMove.Run(_fleet, to, key, sid, (a, b) =>
                {
                    problems.AddRange(SharedDirectoryAccess.KeepWriters(a, b));
                    problems.AddRange(SharedDirectoryAccess.Open(b, Directory.Exists(FleetMove.UpdatesIn(b)) ? FleetMove.UpdatesIn(b) : "")
                        .Where(r => r.State != SharedAccess.Open).Select(r => Path.GetFileName(r.Path)));
                }, (original, copy) =>
                {
                    SharedDirectoryAccess.GrantHolder(original, copy);
                    copied++;
                    f.Display.Report(new Core.Text.WorkProgress(0, 0, Name: T($"{copied:N0} fichier(s) copié(s)", $"{copied:N0} file(s) copied")));
                });
                return true;
            });
            Program.Log($"[Parc] Annuaire et parc déplacés : {from} → {to}" + (problems.Count == 0 ? "" : $" (droits à vérifier : {string.Join(", ", problems.Distinct())})"));
            MessageBox.Show(this,
                T($"L'annuaire et le parc sont copiés et vérifiés dans {to}.\n\nLes postes y passeront seuls. « Postes et parcs » indique ceux qui restent. Recréez votre clé USB d'installation.",
                  $"The directory and the fleet are copied and checked in {to}.\n\nThe PCs will switch by themselves. \"PCs and fleets\" shows how many remain. Create your installation USB drive again.")
                + (problems.Count == 0 ? "" : T($"\n\nDroits à vérifier sur : {string.Join(", ", problems.Distinct())}. Rouvrez « Gérer le parc… » et utilisez « Ouvrir l'annuaire à tous… ».",
                    $"\n\nPermissions to check on: {string.Join(", ", problems.Distinct())}. Reopen \"Manage the fleet…\" and use \"Open the directory to everyone…\".")),
                "Algosafe", MessageBoxButtons.OK, problems.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            Close(); // la fenêtre montrait l'ancien emplacement ; ce poste suit le renvoi dès sa fermeture
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or ArgumentException
                                       or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            Program.Log("[Parc] Déplacement non fait : " + ex);
            SetStatus(ex.Message, error: true);
        }
    }

    private CertificationTrust Trust => new(_fleet.Current, _services);

    /// <summary>Personnes de l'annuaire : à certifier d'abord, puis certifiées (par qui, quand).</summary>
    private void ShowPeople()
    {
        _people.Items.Clear();
        _peopleSids.Clear();
        try
        {
            var trust = Trust;
            var rows = new List<(string Sid, string Text, bool Done)>();
            foreach (var (store, sid) in Stores().SelectMany(s => s.ListDomainSids().Concat(s.ListOffDomain().Select(r => r.Sid)).Select(sid => (Store: s, Sid: sid))).DistinctBy(x => x.Sid))
            {
                var certificates = CertificateStore.For(store);
                byte[]? key;
                try { key = store.Find(sid)?.PublicKey; }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { continue; }
                if (key is null) continue;
                var cert = certificates.Valid(sid, key, trust);
                rows.Add((sid, cert is { } c
                    ? T($"{People.Name(sid)} — certifiée par {People.Name(c.Certificate.CertifierSid)} le {c.Certificate.Timestamp.LocalDateTime:dd/MM/yyyy}",
                        $"{People.Name(sid)} — certified by {People.Name(c.Certificate.CertifierSid)} on {c.Certificate.Timestamp.LocalDateTime:dd/MM/yyyy}")
                    : T($"{People.Name(sid)} — à certifier", $"{People.Name(sid)} — to certify"), cert is not null));
            }
            foreach (var r in rows.OrderBy(r => r.Done).ThenBy(r => r.Text, StringComparer.CurrentCultureIgnoreCase))
            {
                _peopleSids.Add(r.Sid);
                _people.Items.Add(r.Text);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.ForeColor = Color.DarkRed;
            _status.Text = T("Annuaire illisible : ", "Directory unreadable: ") + ex.Message;
        }
    }

    private void CertifySelected()
    {
        if (_people.SelectedIndex < 0) { CertifyOther(); return; }
        var sid = _peopleSids[_people.SelectedIndex];
        using var dlg = new CertifyCodeDialog(People.Name(sid));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Certify(sid, dlg.Code);
    }

    private void CertifyOther()
    {
        using var dlg = new CertifyDialog(_store, _ => true, offDomain: true);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Certify(dlg.Sid!, dlg.SpokenFingerprint);
    }

    /// <summary>Certifie la clé actuelle de <paramref name="sid"/> avec la clé d'installateur, après vérification du code.</summary>
    private void Certify(string sid, string code)
    {
        _status.ForeColor = SystemColors.ControlText;
        try
        {
            var record = Stores().Select(s => s.Find(sid)).FirstOrDefault(r => r is not null) ?? throw new InvalidOperationException(T("Cette personne n'a pas encore de clé Algosafe.", "This person has no Algosafe key yet."));
            if (OffDomainIdentity.IsKeyId(sid)) OffDomainIdentity.Verify(record);
            if (!FolderAccess.FingerprintMatches(record.PublicKey, code, FolderAccess.MinTrustedLength))
                throw new UnauthorizedAccessException(T("Le code ne correspond pas à la clé de cette personne (32 caractères au moins) : ne la certifiez pas et vérifiez avec elle.",
                    "The code does not match this person's key (32 characters at least): do not certify them; check with them."));
            var (installerKey, mySid) = _openKey(_fleet.Current);
            using var key = installerKey;
            if (!Trust.CanCertify(mySid, key.PublicKey, sid))
                throw new UnauthorizedAccessException(T("Vous ne pouvez pas certifier cette personne (installateur seulement, et pas soi-même).", "You cannot certify this person (installers only, and not yourself)."));
            // Même clé dans l'autre annuaire : certifiée là aussi, pour les dossiers qui s'en servent.
            foreach (var s in Stores().Where(s => s.Find(sid) is { } r && r.PublicKey.AsSpan().SequenceEqual(record.PublicKey)))
                CertificateStore.For(s).Certify(sid, record.PublicKey, key, mySid, DateTimeOffset.UtcNow);
            Program.Log($"[Parc] Identité certifiée : {sid}");
            ShowPeople();
            _status.Text = T($"{People.Name(sid)} est certifiée : les membres du parc pourront lui partager des dossiers sans lui demander son empreinte.",
                $"{People.Name(sid)} is certified: fleet members can share folders with them without asking for their fingerprint.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                       or ArgumentException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            Program.Log("[Parc] " + ex.Message);
            _status.ForeColor = Color.DarkRed;
            _status.Text = ex.Message;
        }
    }

    /// <summary>
    /// Licence exigée (0.30.0) : titulaire signé dans les réglages du parc. Un poste du parc sans licence valide de ce
    /// titulaire passe en lecture seule : retirer le fichier de licence ne lève plus le blocage.
    /// </summary>
    private Control LicenceCard(int width)
    {
        var name = new TextBox { Width = width, MaxLength = 120, Text = _fleet.Current.RequiredLicence ?? LicenceService.Last.Licence.Terms?.Licensee ?? "" };
        var state = Theme.Label(_fleet.Current.RequiredLicence is { } r ? T($"Exigée : « {r} ».", $"Required: \"{r}\".") : T("Aucune licence exigée.", "No licence required."), maxWidth: width);
        return Theme.Card(T("Licence exigée", "Required licence"), width + S(28), state,
            Theme.Label(T("Titulaire, tel qu'écrit dans la licence. Les postes de ce parc sans licence valide de ce titulaire passent en lecture seule.",
                          "Licensee, as written in the licence. PCs of this fleet without a valid licence for this licensee become read-only."), Theme.Muted, maxWidth: width),
            name,
            Theme.Row(
                Theme.Button(T("Exiger cette licence", "Require this licence"), () =>
                {
                    if (string.IsNullOrWhiteSpace(name.Text)) { SetStatus(T("Indiquez le titulaire.", "Enter the licensee."), error: true); return; }
                    if (!ConfirmForOldAgents(_fleet.Current.Settings, _fleet.Current.Settings, firstRequiredLicence: _fleet.Current.RequiredLicence is null)) return;
                    Sign(T("Licence exigée sur les postes du parc.", "Licence required on the fleet's PCs."), (r, k, sid) => FleetRules.SetRequiredLicence(r, name.Text, k, sid));
                    state.Text = T($"Exigée : « {name.Text.Trim()} ».", $"Required: \"{name.Text.Trim()}\".");
                }),
                Theme.Button(T("Ne plus exiger", "Stop requiring"), () =>
                {
                    Sign(T("Licence plus exigée.", "Licence no longer required."), (r, k, sid) => FleetRules.SetRequiredLicence(r, null, k, sid));
                    state.Text = T("Aucune licence exigée.", "No licence required.");
                })));
    }

    private static FlowLayoutPanel Stack(params Control[] content)
    {
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Surface, Padding = new Padding(0, 6, 0, 0) };
        stack.Controls.AddRange(content);
        return stack;
    }

    /// <summary>Nombre d'exceptions et d'installateurs, à droite de leur entrée.</summary>
    private void ShowCounts(FleetRecord r)
    {
        _exceptionsSection.Badge = r.Exceptions.Count.ToString();
        _installersSection.Badge = r.Installers.Count.ToString();
        NavFooter = T($"Version {r.Sequence} du parc", $"Fleet version {r.Sequence}");
        RefreshNav();
    }

    /// <summary>Dossier prêt à l'emploi : l'agent de cette version et un script qui l'installe relié à ce parc.</summary>
    private void CreateInstallKit()
    {
        // Choix direct de l'emplacement : un dossier (partage, PC) ou une clé USB.
        using var pick = new FolderBrowserDialog
        {
            Description = T("Où enregistrer le programme d'installation ? Un dossier du partage ou une clé USB.", "Where to save the installation program? A folder on the share or a USB drive."),
            UseDescriptionForTitle = true, ShowNewFolderButton = true,
            InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(_fleet.Path).TrimEnd('\\')) ?? "",
        };
        if (pick.ShowDialog(this) != DialogResult.OK) return;
        using var dlg = new InstallKitDialog(_config, _fleet, pick.SelectedPath);
        if (dlg.ShowDialog(this) == DialogResult.OK) SetStatus(dlg.Done ?? "");
    }

    private void Show(FleetRecord r)
    {
        _version.Text = $"Version {r.Sequence} — {r.Change} ({r.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}, {People.Name(r.SignerSid)})";
        _settings.Value = r.Settings;
        _exceptions.Items.Clear();
        foreach (var e in r.Exceptions) _exceptions.Items.Add(T($"{e.Label} ({e.Sids.Count} pers.) : {e.Settings.Describe()}", $"{e.Label} ({e.Sids.Count} people): {e.Settings.Describe()}"));
        ShowSurvey();
        ShowMembers(r);
        _installers.Items.Clear();
        foreach (var i in r.Installers) _installers.Items.Add(T($"{People.Name(i.Sid)} — empreinte {Convert.ToHexString(SigningPublicKey.FingerprintOf(i.SigningKey))[..16]}…", $"{People.Name(i.Sid)} — fingerprint {Convert.ToHexString(SigningPublicKey.FingerprintOf(i.SigningKey))[..16]}…"));
    }

    private void ShowSurvey()
    {
        var versions = string.Join(", ", _survey.Versions.OrderBy(v => v.Key).Select(v => $"{v.Key} × {v.Value}"));
        _posts.Text = T($"{_survey.Following} poste(s) suivent ce parc" + (versions.Length > 0 ? $" (versions : {versions})" : "")
                      + $", {_survey.WithoutFleet} sans parc. Autres parcs repérés : {_survey.Others.Count}.",
                      $"{_survey.Following} PC(s) follow this fleet" + (versions.Length > 0 ? $" (versions: {versions})" : "")
                      + $", {_survey.WithoutFleet} without a fleet. Other fleets found: {_survey.Others.Count}.");
        if (FleetService.NotMovedYet(_config, _fleet) is { } late)
            _posts.Text += "\n" + (late == 0
                ? T($"Parc déplacé : tous les postes connus sont passés au nouvel emplacement. L'ancien ({_config.FleetMovedFrom}) ne sert plus qu'aux postes éteints depuis longtemps.",
                    $"Fleet moved: all known PCs have switched to the new location. The old one ({_config.FleetMovedFrom}) is now only useful to PCs that have been off for a long time.")
                : T($"Parc déplacé : {late} poste(s) pas encore passé(s) au nouvel emplacement. Gardez les dossiers de l'ancien ({_config.FleetMovedFrom}).",
                    $"Fleet moved: {late} PC(s) have not switched to the new location yet. Keep the folders at the old one ({_config.FleetMovedFrom})."));
        _others.Items.Clear();
        _otherFleets.Clear();
        foreach (var (f, posts) in _survey.Others)
        {
            FleetDirectory? loaded = null;
            try { loaded = FleetDirectory.Load(f.Path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { }
            _otherFleets.Add((f, loaded));
            var who = loaded is null ? T("injoignable", "unreachable") : string.Join(", ", loaded.Current.Installers.Select(i => People.Name(i.Sid)));
            var merged = f.MergedInto == _fleet.Fingerprint ? T(" — rattaché à ce parc", " — merged into this fleet") : f.MergedInto is not null ? T(" — rattaché à un autre parc", " — merged into another fleet") : "";
            _others.Items.Add(T($"{f.Path} — {f.Fingerprint[..8]}… — {posts} poste(s) — installateurs : {who}{merged}", $"{f.Path} — {f.Fingerprint[..8]}… — {posts} PC(s) — installers: {who}{merged}"));
        }
    }

    /// <summary>Rattache ce parc à un autre : ses postes passeront d'eux-mêmes à l'autre parc. Plus aucune modification ensuite.</summary>
    private void MergeThis()
    {
        var target = _others.SelectedIndex >= 0 ? _otherFleets[_others.SelectedIndex].Fleet.Path : "";
        using var dlg = new FleetMergeDialog(target);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (MessageBox.Show(this, T($"Rattacher ce parc à {dlg.TargetPath} ?\n\nTous les postes qui suivent ce parc suivront l'autre parc, ses réglages et ses " +
                "installateurs (qui valideront leurs mises à jour). Ce parc ne pourra plus être modifié. Pensez à demander ensuite aux installateurs de " +
                "l'autre parc de reprendre vos installateurs et exceptions.",
                $"Merge this fleet into {dlg.TargetPath}?\n\nEvery PC that follows this fleet will follow the other fleet, its settings and its " +
                "installers (who will approve their updates). This fleet can no longer be changed. Then ask the installers of " +
                "the other fleet to take over your installers and exceptions."), "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        Sign(T("Parc rattaché : ses postes passeront à l'autre parc dans l'heure.", "Fleet merged: its PCs will move to the other fleet within the hour."), (r, k, sid) => FleetRules.MergeInto(_fleet, dlg.Target!, dlg.Fingerprint, k, sid));
        if (_fleet.Current.MergedInto is not null) { MessageBox.Show(this, _status.Text, "Algosafe"); Close(); }
    }

    /// <summary>Reprend les installateurs et exceptions d'un parc rattaché à celui-ci.</summary>
    private void ImportFrom()
    {
        if (_others.SelectedIndex < 0) { _status.Text = T("Choisissez d'abord un parc dans la liste.", "First choose a fleet in the list."); return; }
        var (f, loaded) = _otherFleets[_others.SelectedIndex];
        if (loaded is null || loaded.Current.MergedInto?.Fingerprint != _fleet.Fingerprint)
        { _status.Text = T("Seul un parc rattaché à celui-ci (par un de ses installateurs) peut être repris.", "Only a fleet merged into this one (by one of its installers) can be taken over."); return; }
        var newInstallers = loaded.Current.Installers.Where(i => _fleet.Current.Installer(i.Sid) is null).ToList();
        if (MessageBox.Show(this, T($"Reprendre du parc {f.Path} :\n\n• installateurs : {(newInstallers.Count == 0 ? "aucun nouveau" : string.Join(", ", newInstallers.Select(i => People.Name(i.Sid))))}\n" +
                $"• exceptions : {loaded.Current.Exceptions.Count}\n\nContinuer ?",
                $"Take over from the fleet {f.Path}:\n\n• installers: {(newInstallers.Count == 0 ? "no new one" : string.Join(", ", newInstallers.Select(i => People.Name(i.Sid))))}\n" +
                $"• exceptions: {loaded.Current.Exceptions.Count}\n\nContinue?"), "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        foreach (var i in newInstallers) Sign(T($"{People.Name(i.Sid)} est installateur.", $"{People.Name(i.Sid)} is an installer."), (r, k, sid) => FleetRules.AddInstaller(r, i, k, sid));
        if (loaded.Current.Exceptions.Count > 0)
            Sign(T("Exceptions reprises.", "Exceptions taken over."), (r, k, sid) => FleetRules.ImportExceptions(r, loaded.Current, k, sid));
    }

    private FleetException? SelectedException =>
        _exceptions.SelectedIndex >= 0 ? _fleet.Current.Exceptions[_exceptions.SelectedIndex] : null;

    /// <summary>Signe une nouvelle version avec la clé de l'installateur et l'ajoute sur le partage.</summary>
    /// <summary>
    /// Imposer le démarrage automatique ajoute un champ que les agents antérieurs à 0.4.0 ne connaissent pas : ils refuseraient
    /// cette version des réglages du parc (et donc les mises à jour validées par l'installateur). On prévient s'il en reste.
    /// </summary>
    private bool ConfirmForOldAgents(FleetSettings next, FleetSettings? before, bool firstIndividual = false, bool firstRequiredLicence = false)
    {
        // Réglage nouvellement imposé qu'un agent plus ancien ne comprend pas : il refuserait toute la version du parc.
        var needed = new List<(Version Min, string Name)>();
        if (firstIndividual) needed.Add((new Version(0, 17), T("Réglages individuels", "Individual settings")));
        if (firstRequiredLicence) needed.Add((new Version(0, 30), T("Licence exigée", "Required licence")));
        if (next.AutoStart is not null && before?.AutoStart is null) needed.Add((new Version(0, 4), T("Démarrage à l'ouverture de session", "Start at sign-in")));
        if (next.PersonalFolders is not null && before?.PersonalFolders is null) needed.Add((new Version(0, 5), T("Dossier personnel", "Personal folder")));
        if (next.SharedAccount is not null && before?.SharedAccount is null) needed.Add((new Version(0, 5), T("Compte partagé", "Shared account")));
        if (next.FolderIcon is not null && before?.FolderIcon is null) needed.Add((new Version(0, 6), T("Icône des dossiers", "Folder icon")));
        if (next.PostQuantum is not null && before?.PostQuantum is null) needed.Add((new Version(0, 31), T("Protection post-quantique", "Post-quantum protection")));
        if (needed.Count == 0) return true;
        var min = needed.Max(n => n.Min)!; // liste non vide
        int old = FleetService.OlderThan(_survey, min);
        if (old == 0) return true;
        var names = string.Join(", ", needed.Select(n => $"« {n.Name} »"));
        var minText = $"{min.Major}.{min.Minor}.0";
        return MessageBox.Show(this,
            T($"{old} poste(s) de ce parc ont un agent antérieur à {minText}. Ils ne comprendront pas {names} : "
              + "ils refuseront ces réglages du parc et ne recevront plus les mises à jour que vous validez.\n\n"
              + $"Mieux vaut attendre que tous les postes soient en {minText} ou plus (versions indiquées ci-dessus). Enregistrer quand même ?",
              $"{old} PC(s) in this fleet run an agent older than {minText}. They will not understand {names.Replace("« ", "\"").Replace(" »", "\"")}: "
              + "they will refuse these fleet settings and will no longer receive the updates you approve.\n\n"
              + $"Better wait until every PC runs {minText} or later (versions shown above). Save anyway?"),
            "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private void Sign(string done, Func<FleetRecord, SigningKey, string, FleetRecord> change)
    {
        _status.ForeColor = SystemColors.ControlText;
        try
        {
            var (installerKey, sid) = _openKey(_fleet.Current);
            using var key = installerKey;
            var next = change(_fleet.Current, key, sid);
            _fleet.Append(next);
            Program.Log($"[Parc] Version {next.Sequence} : {next.Change}");
            Show(next);
            _status.Text = done + T(" Les agents l'appliqueront dans l'heure.", " The agents will apply it within the hour.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                       or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log("[Parc] " + ex);
            _status.ForeColor = Color.DarkRed;
            _status.Text = ex.Message;
            Show(_fleet.Current);
        }
    }

    private void EditException(FleetException? current)
    {
        using var dlg = new FleetExceptionDialog(_store, current);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!ConfirmForOldAgents(dlg.Settings, current?.Settings)) return;
        if (current is not null && !string.Equals(current.Label, dlg.ExceptionName, StringComparison.OrdinalIgnoreCase))
            Sign(T("Exception renommée.", "Exception renamed."), (r, k, sid) => FleetRules.SetException(r, current.Label, [], FleetSettings.None, k, sid));
        Sign(T($"Exception « {dlg.ExceptionName} » enregistrée.", $"Exception \"{dlg.ExceptionName}\" saved."), (r, k, sid) => FleetRules.SetException(r, dlg.ExceptionName, dlg.Sids, dlg.Settings, k, sid));
    }

    /// <summary>Personne choisie dans « Membres ».</summary>
    private string? SelectedMember => _members.SelectedIndex >= 0 && _members.SelectedIndex < _memberSids.Count ? _memberSids[_members.SelectedIndex] : null;

    /// <summary>Liste des services déjà vérifiée sur ce poste (pour les services, rôles et réglages des responsables).</summary>
    private Core.Services.ServiceListRecord? Services()
    {
        try
        {
            var path = InstallKitDialog.DefaultServicesPath(_config, _fleet.Path);
            if (path is null || !Core.Services.ServiceDirectory.Exists(path) || !Core.Services.ServiceDirectory.IsPinned(path, PinStore.Default())) return null;
            return Core.Services.ServiceDirectory.LoadPinned(path, PinStore.Default()).Current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Program.Log("[Parc] Liste des services illisible : " + ex.Message);
            return null;
        }
    }

    /// <summary>« Membres » : chaque personne connue, ses rôles et les réglages qui s'appliquent à elle, avec leur origine.</summary>
    private void ShowMembers(FleetRecord r)
    {
        var services = Services();
        List<string> offDomain = [];
        try { var l = _store.ListOffDomain(); People.Learn(l); offDomain = l.Select(p => p.Sid).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _memberSids.Clear();
        _memberSids.AddRange(MemberSettings.KnownPeople(r, services, offDomain).OrderBy(s => People.Name(s), StringComparer.CurrentCultureIgnoreCase));
        _members.Items.Clear();
        foreach (var sid in _memberSids)
        {
            var roles = MemberSettings.Roles(r, services, sid);
            var mark = r.Person(sid) is not null ? " ●" : "";
            _members.Items.Add($"{People.Name(sid)}{mark}" + (roles.Count > 0 ? " — " + string.Join(", ", roles) : "")
                + T(" — réglages : ", " — settings: ") + MemberSettings.Effective(r, services, sid).Describe());
        }
        _membersSection.Badge = _memberSids.Count.ToString();
        ShowMemberDetail();
    }

    private void ShowMemberDetail()
    {
        if (SelectedMember is not { } sid)
        {
            _memberDetail.Text = T("Choisissez une personne pour voir d'où viennent ses réglages. ● = réglages individuels.", "Choose a person to see where their settings come from. ● = individual settings.");
            return;
        }
        var origins = MemberSettings.Origins(_fleet.Current, Services(), sid);
        _memberDetail.Text = origins.Count == 0
            ? T($"{People.Name(sid)} : aucun réglage imposé, la personne choisit elle-même.", $"{People.Name(sid)}: no enforced setting, the person chooses.")
            : People.Name(sid) + T(" — du plus faible au plus fort :\n", " — from weakest to strongest:\n") + string.Join("\n", origins.Select(o => $"• {o.Label} : {o.Settings.Describe()}"));
    }

    /// <summary>Réglages individuels d'une personne de la liste, ou d'une autre choisie dans l'annuaire.</summary>
    private void EditMember(bool other)
    {
        string? sid = SelectedMember;
        if (other || sid is null)
        {
            using var pick = new PickPersonDialog(_store, T("Réglages individuels pour…", "Individual settings for…"));
            if (pick.ShowDialog(this) != DialogResult.OK) return;
            sid = pick.Sid!;
        }
        var current = _fleet.Current.Person(sid)?.Settings ?? FleetSettings.None;
        using var dlg = new PersonSettingsDialog(T($"Réglages individuels — {People.Name(sid)}", $"Individual settings — {People.Name(sid)}"),
            T("Ils passent devant les réglages du parc, les groupes et les responsables de service. « Comme le parc » : rien d'individuel pour ce réglage.",
              "They take precedence over the fleet settings, the groups and the department managers. \"As the fleet\": nothing individual for this setting."),
            new SettingsEditor(forException: true), current);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Settings == current) return;
        if (!ConfirmForOldAgents(dlg.Settings, current, firstIndividual: _fleet.Current.People is null && !dlg.Settings.IsEmpty)) return;
        var name = People.Name(sid);
        Sign(dlg.Settings.IsEmpty ? T($"Réglages individuels de {name} retirés.", $"Individual settings of {name} removed.") : T($"Réglages individuels de {name} enregistrés.", $"Individual settings of {name} saved."),
            (r, k, me) => FleetRules.SetPerson(r, sid!, name, dlg.Settings, k, me));
    }

    private void RemoveException()
    {
        if (SelectedException is not { } e) return;
        if (MessageBox.Show(this, T($"Retirer l'exception « {e.Label} » ?", $"Remove the exception \"{e.Label}\"?"), "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Sign(T("Exception retirée.", "Exception removed."), (r, k, sid) => FleetRules.SetException(r, e.Label, [], FleetSettings.None, k, sid));
    }

    private void AddInstaller()
    {
        using var dlg = new FleetInstallerDialog(_store);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Sign(T($"{dlg.Installer!.Name} est installateur.", $"{dlg.Installer!.Name} is an installer."), (r, k, sid) => FleetRules.AddInstaller(r, dlg.Installer!, k, sid));
    }

    private void RemoveInstaller()
    {
        if (_installers.SelectedIndex < 0) return;
        var who = _fleet.Current.Installers[_installers.SelectedIndex];
        if (_fleet.Current.Installers.Count == 1)
        {
            // Sans installateur, plus personne ne pourrait modifier ces réglages ni valider de mise à jour (0.36.5).
            _status.ForeColor = Color.DarkRed;
            _status.Text = T("Impossible de retirer le dernier installateur : ajoutez-en d'abord un autre.", "Cannot remove the last installer: add another one first.");
            return;
        }
        var self = who.Sid == FleetService.CurrentSid(_config);
        var question = self
            ? T($"Vous retirer des installateurs ?\n\nVous ne pourrez plus modifier les réglages du parc ni valider les mises à jour ; seul un autre installateur pourra vous rajouter.",
                $"Remove yourself from the installers?\n\nYou will no longer be able to change the fleet settings or approve updates; only another installer can add you back.")
            : T($"Retirer {People.Name(who.Sid)} des installateurs ?", $"Remove {People.Name(who.Sid)} from the installers?");
        if (MessageBox.Show(this, question, "Algosafe", MessageBoxButtons.YesNo, self ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
                self ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
        Sign(T("Installateur retiré.", "Installer removed."), (r, k, sid) => FleetRules.RemoveInstaller(r, who.Sid, k, sid));
    }
}
