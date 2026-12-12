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
        People.Learn(store);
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

        var posts = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, BackColor = Theme.Surface };
        posts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        posts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        posts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        posts.Controls.Add(_posts, 0, 0);
        posts.Controls.Add(Theme.Label(T("Autres parcs repérés :", "Other fleets found:"), font: Theme.Section), 0, 1);
        _others.Dock = DockStyle.Fill;
        posts.Controls.Add(_others, 0, 2);
        posts.SizeChanged += (_, _) => _posts.MaximumSize = new Size(Math.Max(S(200), posts.Width - S(10)), 0);
        AddSection(new Section("posts", Theme.Icon.Devices, T("Postes et parcs", "PCs and fleets"), T("Postes et autres parcs", "PCs and other fleets"), () => posts)
        {
            Subtitle = T("D'après les fiches de présence des partages (indicatif).", "From the presence records on the shares (indicative)."), Fill = true,
            Actions = () => [Theme.Button(T("Reprendre ses installateurs et exceptions…", "Take over its installers and exceptions…"), ImportFrom), Theme.Button(T("Rattacher ce parc à un autre…", "Merge this fleet into another…"), MergeThis)],
        });

        Show(fleet.Current);
        ShowPeople();
        Select(0);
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
            var certificates = CertificateStore.For(_store);
            var rows = new List<(string Sid, string Text, bool Done)>();
            foreach (var sid in _store.ListDomainSids().Concat(_store.ListOffDomain().Select(r => r.Sid)).Distinct())
            {
                byte[]? key;
                try { key = _store.Find(sid)?.PublicKey; }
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
            var record = _store.Find(sid) ?? throw new InvalidOperationException(T("Cette personne n'a pas encore de clé Algosafe.", "This person has no Algosafe key yet."));
            if (OffDomainIdentity.IsKeyId(sid)) OffDomainIdentity.Verify(record);
            if (!FolderAccess.FingerprintMatches(record.PublicKey, code))
                throw new UnauthorizedAccessException(T("Le code ne correspond pas à la clé de cette personne (16 caractères au moins) : ne la certifiez pas et vérifiez avec elle.",
                    "The code does not match this person's key (16 characters at least): do not certify them; check with them."));
            var (installerKey, mySid) = _openKey(_fleet.Current);
            using var key = installerKey;
            if (!Trust.CanCertify(mySid, key.PublicKey, sid))
                throw new UnauthorizedAccessException(T("Vous ne pouvez pas certifier cette personne (installateur seulement, et pas soi-même).", "You cannot certify this person (installers only, and not yourself)."));
            CertificateStore.For(_store).Certify(sid, record.PublicKey, key, mySid, DateTimeOffset.UtcNow);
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
        if (needed.Count == 0) return true;
        var min = needed.Max(n => n.Min);
        int old = _survey.Versions.Where(v => !Version.TryParse(v.Key, out var ver) || ver < min)
            .Sum(v => int.TryParse(v.Value, out var n) ? n : 0);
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

/// <summary>Réglages imposés à une seule personne : tout « Libre » / « Comme le parc » les retire.</summary>
internal sealed class PersonSettingsDialog : SimpleDialog
{
    private readonly SettingsEditor _editor;

    public PersonSettingsDialog(string title, string help, SettingsEditor editor, FleetSettings current) : base(title, T("Enregistrer", "Save"))
    {
        _editor = editor;
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = help });
        AddFull(_editor);
        _editor.Value = current;
    }

    public FleetSettings Settings { get; private set; } = FleetSettings.None;

    protected override bool Accept()
    {
        Settings = _editor.Value;
        return true;
    }
}

/// <summary>Une exception : son nom, les personnes concernées, les réglages qui changent pour elles.</summary>
internal sealed class FleetExceptionDialog : SimpleDialog
{
    private readonly TextBox _label = new() { Width = 360 };
    private readonly TextBox _people = new() { Width = 360, Height = 110, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly ComboBox _offDomainPeople = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly List<IdentityRecord> _known;
    private readonly SettingsEditor _settings = new(forException: true);

    public FleetExceptionDialog(IdentityStore store, FleetException? current) : base(T("Exception aux réglages du parc", "Exception to the fleet settings"), T("Enregistrer", "Save"))
    {
        _known = SafeList(store);
        foreach (var p in _known) _offDomainPeople.Items.Add($"{p.Name} ({p.Sid[..10]}…)");
        AddRow(T("Nom :", "Name:"), _label);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = T("Personnes, une par ligne : compte du domaine (DOMAINE\\nom) ou identifiant K-… d'une personne sans domaine.", "People, one per line: domain account (DOMAIN\\name) or K-… identifier of a person without a domain.") });
        AddRow(T("Personnes :", "People:"), _people);
        var add = new Button { Text = T("Ajouter", "Add"), AutoSize = true, Enabled = _known.Count > 0 };
        add.Click += (_, _) =>
        {
            if (_offDomainPeople.SelectedIndex < 0) return;
            var p = _known[_offDomainPeople.SelectedIndex];
            _people.AppendText((_people.Text.Length == 0 || _people.Text.EndsWith('\n') ? "" : Environment.NewLine) + $"{p.Sid}  # {p.Name}" + Environment.NewLine);
        };
        AddRow(T("Sans domaine :", "Without a domain:"), _offDomainPeople, add);
        AddFull(_settings);
        if (current is not null)
        {
            _label.Text = current.Label;
            _people.Text = string.Join(Environment.NewLine, current.Sids.Select(s => OffDomainIdentity.IsKeyId(s) ? $"{s}  # {People.Name(s)}" : People.Name(s)));
            _settings.Value = current.Settings;
        }
    }

    private static List<IdentityRecord> SafeList(IdentityStore store)
    {
        try { var l = store.ListOffDomain().ToList(); People.Learn(l); return l; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public string ExceptionName => _label.Text.Trim();
    public List<string> Sids { get; } = [];
    public FleetSettings Settings => _settings.Value;

    protected override bool Accept()
    {
        if (ExceptionName.Length == 0) throw new ArgumentException(T("Donnez un nom à l'exception (par exemple « Équipe de nuit »).", "Give the exception a name (for example \"Night shift\")."));
        Sids.Clear();
        foreach (var raw in _people.Lines)
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            var sid = OffDomainIdentity.IsKeyId(line) ? line : ShareForm.SidOf(line) ?? throw new ArgumentException(T($"Compte introuvable : {line}", $"Account not found: {line}"));
            if (!Sids.Contains(sid)) Sids.Add(sid);
        }
        if (Sids.Count == 0) throw new ArgumentException(T("Indiquez au moins une personne.", "Enter at least one person."));
        if (Settings.IsEmpty) throw new ArgumentException(T("Choisissez au moins un réglage qui change pour ces personnes.", "Choose at least one setting that changes for these people."));
        return true;
    }
}

/// <summary>Nouvel installateur : compte ou personne sans domaine, et empreinte lue de vive voix.</summary>
internal sealed class FleetInstallerDialog : SimpleDialog
{
    private readonly IdentityStore _store;
    private readonly PersonPicker _who;
    private readonly TextBox _fingerprint = new() { Width = 320, CharacterCasing = CharacterCasing.Upper };

    public FleetInstallerDialog(IdentityStore store) : base(T("Ajouter un installateur", "Add an installer"), T("Ajouter", "Add"))
    {
        _store = store;
        _who = new PersonPicker(store, domain: !PcIdentity.HasOffDomainIdentity, offDomain: PcIdentity.OffDomainAllowed);
        AddFull(new Label { Text = T("Personne :", "Person:"), AutoSize = true });
        AddFull(_who);
        AddRow(T("Empreinte lue :", "Fingerprint read:"), _fingerprint);
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = T("Demandez à la personne d'ouvrir « Mon empreinte » dans son agent et de vous lire, de vive voix, au moins les 16 premiers caractères (4 groupes). " +
                   "Un installateur peut faire installer un programme sur tous les postes : choisissez quelqu'un de confiance.",
                   "Ask the person to open \"My fingerprint\" in their agent and to read you, aloud, at least the first 16 characters (4 groups). " +
                   "An installer can have a program installed on every PC: choose someone you trust."),
        });
    }

    public FleetInstaller? Installer { get; private set; }

    protected override bool Accept()
    {
        var sid = _who.ResolveSid() ?? throw new ArgumentException(_who.TypedText.Length == 0 ? T("Choisissez une personne dans la liste.", "Choose a person from the list.") : T("Compte introuvable dans le domaine.", "Account not found in the domain."));
        Installer = FleetRules.InstallerFromStore(_store, sid, People.Name(sid), _fingerprint.Text);
        return true;
    }
}

/// <summary>Parc cible d'un rattachement : emplacement et empreinte donnée par un de ses installateurs.</summary>
internal sealed class FleetMergeDialog : SimpleDialog
{
    private readonly TextBox _path = new() { Width = 360 };
    private readonly TextBox _fingerprint = new() { Width = 360, CharacterCasing = CharacterCasing.Upper };

    public FleetMergeDialog(string path) : base(T("Rattacher ce parc à un autre", "Merge this fleet into another"), T("Rattacher", "Merge"))
    {
        _path.Text = path;
        AddRow(T("Parc à rejoindre :", "Fleet to join:"), _path, Browse(_path, T("Dossier du partage de l'autre parc (qui contient .algosafe-parc)", "The other fleet's share folder (containing .algosafe-parc)"), FleetDirectory.DefaultName));
        AddRow(T("Son empreinte :", "Its fingerprint:"), _fingerprint);
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T("Demandez l'empreinte à un installateur de l'autre parc (« Gérer le parc… ») et recopiez-en au moins 16 caractères. " +
                   "Ne vous fiez pas seulement au parc trouvé sur le partage : quelqu'un aurait pu le déposer.",
                   "Ask an installer of the other fleet for its fingerprint (\"Manage the fleet…\") and copy at least 16 characters of it. " +
                   "Do not rely only on the fleet found on the share: someone could have put it there."),
        });
    }

    public string TargetPath => _path.Text.Trim();
    public string Fingerprint => _fingerprint.Text;
    public FleetDirectory? Target { get; private set; }

    protected override bool Accept()
    {
        Target = FleetDirectory.Load(TargetPath);
        var expected = Fingerprint.Replace(" ", "").ToUpperInvariant();
        if (expected.Length < 16) throw new ArgumentException(T("Recopiez au moins 16 caractères de l'empreinte.", "Copy at least 16 characters of the fingerprint."));
        if (!Target.Fingerprint.StartsWith(expected, StringComparison.Ordinal)) throw new InvalidDataException(T("Ce parc ne correspond pas à l'empreinte donnée.", "This fleet does not match the given fingerprint."));
        return true;
    }
}

/// <summary>Empreinte des réglages du parc, à donner pour chaque installation.</summary>
internal sealed class FleetFingerprintDialog : Form
{
    public static string Format(string hex) => string.Join(" ", Enumerable.Range(0, hex.Length / 4).Select(i => hex.Substring(i * 4, 4)));

    public FleetFingerprintDialog(FleetDirectory fleet)
    {
        Text = T("Algosafe — réglages du parc créés", "Algosafe — fleet settings created");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = T($"Vous êtes installateur du parc ({fleet.Path}).\n\nPour qu'un poste suive ces réglages et installe les versions que vous validez, " +
                   "saisissez cette empreinte à son installation (assistant, ou algosafe-agent installer --parc-empreinte), ou dans « Réglages… » " +
                   "pour un poste déjà installé. Gardez-la : elle est aussi affichée dans « Gérer le parc… ».",
                   $"You are the installer of the fleet ({fleet.Path}).\n\nFor a PC to follow these settings and install the versions you approve, " +
                   "enter this fingerprint when installing it (wizard, or algosafe-agent installer --parc-empreinte), or in \"Settings…\" " +
                   "for a PC already installed. Keep it: it is also shown in \"Manage the fleet…\"."),
        });
        layout.Controls.Add(new TextBox { ReadOnly = true, Width = 520, Text = Format(fleet.Fingerprint) });
        var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
        layout.Controls.Add(ok);
        AcceptButton = ok;
        Controls.Add(layout);
    }
}

/// <summary>
/// Programme d'installation des postes : copie l'agent en cours (et algosafe.exe de même version) dans un dossier, avec
/// installer-algosafe.cmd qui l'installe sur le poste et épingle les réglages du parc (et la liste des services si ce poste
/// en suit une). Aucune clé ni aucun secret dans le dossier : seulement des emplacements et des empreintes publiques.
/// </summary>
internal sealed class InstallKitDialog : SimpleDialog
{
    public const string ScriptName = "installer-algosafe.cmd";
    private readonly FleetDirectory _fleet;
    private readonly TextBox _target = new() { Width = 420 };
    private readonly CheckBox _includeServices = new() { AutoSize = true, Text = T("Inclure la liste des services : chaque poste l'épinglera sans demander son empreinte", "Include the department list: each PC will pin it without asking for its fingerprint") };
    private readonly TextBox _servicesPath = new() { Width = 420 };
    private readonly TextBox _servicesFingerprint = new() { Width = 420, CharacterCasing = CharacterCasing.Upper };
    private readonly Label _servicesHelp = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    private bool _servicesPinned;
    /// <summary>Liste retenue à la création, vérifiée sur ce poste (null : non incluse).</summary>
    private Core.Services.ServiceDirectory? _services;
    private readonly CheckBox _desktop = new() { AutoSize = true, Text = T("Icône Algosafe sur le Bureau des postes", "Algosafe icon on the PCs' Desktop") };

    public InstallKitDialog(AgentConfig config, FleetDirectory fleet, string target)
        : base(T("Programme d'installation des postes", "Installation program for the PCs"), T("Créer", "Create"))
    {
        _fleet = fleet;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T($"L'agent {Program.Version} et « {ScriptName} » sont enregistrés à l'emplacement choisi. Sur chaque poste, un double-clic sur ce script installe Algosafe " +
                     "(sans droit administrateur) et le relie à ce parc : il suivra vos réglages et les versions que vous validez. " +
                     "Sur le partage, ce dossier ne doit être modifiable que par les installateurs : quiconque peut y écrire pourrait remplacer le programme installé sur les postes. " +
                     "Une clé USB doit rester sous votre contrôle, pour la même raison.",
                     $"Agent {Program.Version} and \"{ScriptName}\" are saved in the chosen location. On each PC, double-clicking this script installs Algosafe " +
                     "(no administrator rights) and links it to this fleet: it will follow your settings and the versions you approve. " +
                     "On the share, only installers must be able to modify this folder: anyone who can write there could replace the program installed on the PCs. " +
                     "A USB drive must stay under your control, for the same reason."),
        });
        _target.Text = target;
        var browse = new Button { Text = T("Parcourir…", "Browse…"), AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var f = new FolderBrowserDialog { Description = T("Dossier du programme d'installation", "Installation program folder"), UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (Directory.Exists(_target.Text)) f.InitialDirectory = _target.Text;
            if (f.ShowDialog() == DialogResult.OK) _target.Text = f.SelectedPath;
        };
        AddRow(T("Dossier :", "Folder:"), _target, browse);
        AddFull(_desktop);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = T("Réglages du parc : ", "Fleet settings: ") + UncPath(fleet.Path) });

        // Liste des services : son empreinte vient de CE poste (liste déjà épinglée, ou empreinte saisie et vérifiée ici),
        // jamais de ce que les postes trouveront sur le partage.
        AddFull(_includeServices);
        var browseServices = new Button { Text = T("Parcourir…", "Browse…"), AutoSize = true };
        browseServices.Click += (_, _) =>
        {
            using var f = new FolderBrowserDialog { Description = T("Dossier .algosafe-services de la liste des services", "Department list .algosafe-services folder"), UseDescriptionForTitle = true };
            if (Directory.Exists(_servicesPath.Text)) f.InitialDirectory = _servicesPath.Text;
            if (f.ShowDialog() == DialogResult.OK) { _servicesPath.Text = f.SelectedPath; RefreshServices(); }
        };
        AddRow(T("Liste :", "List:"), _servicesPath, browseServices);
        AddRow(T("Empreinte :", "Fingerprint:"), _servicesFingerprint);
        AddFull(_servicesHelp);
        _servicesPath.Text = DefaultServicesPath(config, fleet.Path) ?? "";
        _servicesPath.Leave += (_, _) => RefreshServices();
        RefreshServices(initial: true);
        _includeServices.CheckedChanged += (_, _) => UpdateServicesControls();
    }

    /// <summary>Emplacement proposé : celui réglé sur ce poste, sinon à côté du premier dossier, sinon à côté des réglages du parc.</summary>
    internal static string? DefaultServicesPath(AgentConfig config, string fleetPath)
    {
        if (config.Services is { Length: > 0 } configured) return configured;
        var candidates = new List<string>();
        if (config.Folders.FirstOrDefault()?.SharePath is { } share) candidates.Add(ShareLayout.ServicesPath(config, share));
        if (config.LastServices is { Length: > 0 } last) candidates.Add(last);
        if (Path.GetDirectoryName(Path.GetFullPath(fleetPath).TrimEnd('\\', '/')) is { } parent) candidates.Add(Path.Combine(parent, Core.Services.ServiceDirectory.DefaultName));
        try { return candidates.FirstOrDefault(Core.Services.ServiceDirectory.Exists) ?? candidates.FirstOrDefault(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return candidates.FirstOrDefault(); }
    }

    /// <summary>Relit l'emplacement : empreinte affichée si la liste est déjà épinglée ici, sinon à saisir.</summary>
    private void RefreshServices(bool initial = false)
    {
        var path = _servicesPath.Text.Trim();
        _servicesPinned = false;
        bool exists = false;
        try
        {
            exists = path.Length > 0 && Path.IsPathFullyQualified(path) && Core.Services.ServiceDirectory.Exists(path);
            if (exists && Core.Services.ServiceDirectory.IsPinned(path, PinStore.Default()))
            {
                var d = Core.Services.ServiceDirectory.LoadPinned(path, PinStore.Default());
                _servicesFingerprint.Text = FleetFingerprintDialog.Format(Convert.ToHexString(d.Versions[0].Hash()));
                _servicesPinned = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log($"[Programme d'installation] Liste des services illisible : {ex.Message}");
            _servicesHelp.Text = T("Liste des services illisible ou différente de celle épinglée sur ce poste : ", "Department list unreadable or different from the one pinned on this PC: ") + ex.Message;
            _servicesHelp.ForeColor = Color.DarkRed;
            if (initial) _includeServices.Checked = false;
            UpdateServicesControls(keepHelp: true);
            return;
        }
        if (!_servicesPinned && _servicesFingerprint.ReadOnly) _servicesFingerprint.Text = "";
        if (initial) _includeServices.Checked = exists;
        _servicesHelp.ForeColor = SystemColors.ControlText;
        _servicesHelp.Text = !exists
            ? T("Aucune liste des services à cet emplacement. Sans elle, les postes ne connaîtront pas les responsables de récupération tant qu'on ne la leur aura pas donnée (« Réglages… »).",
                "No department list at this location. Without it, the PCs will not know the recovery managers until it is given to them (\"Settings…\").")
            : _servicesPinned
                ? T("Empreinte de la liste déjà vérifiée sur ce poste. Vérifiez qu'elle commence comme celle donnée par le responsable des services.",
                    "Fingerprint of the list already checked on this PC. Check that it starts like the one given by the departments manager.")
                : T("Cette liste n'est pas encore vérifiée sur ce poste : saisissez l'empreinte donnée par le responsable des services (au moins 16 caractères). Elle est comparée à la liste avant d'être incluse.",
                    "This list is not yet checked on this PC: enter the fingerprint given by the departments manager (at least 16 characters). It is compared with the list before being included.");
        UpdateServicesControls(keepHelp: true);
    }

    private void UpdateServicesControls(bool keepHelp = false)
    {
        var on = _includeServices.Checked;
        _servicesPath.Enabled = on;
        _servicesFingerprint.Enabled = on;
        _servicesFingerprint.ReadOnly = _servicesPinned;
        _servicesHelp.Visible = on;
        if (!keepHelp && on) RefreshServices();
    }

    /// <summary>Liste à inclure, vérifiée sur ce poste : déjà épinglée, ou épinglée ici avec l'empreinte saisie.</summary>
    private Core.Services.ServiceDirectory? VerifiedServices()
    {
        if (!_includeServices.Checked) return null;
        var path = _servicesPath.Text.Trim();
        if (path.Length == 0 || !Path.IsPathFullyQualified(path) || !Core.Services.ServiceDirectory.Exists(path))
            throw new ArgumentException(T("Aucune liste des services à cet emplacement : choisissez son dossier .algosafe-services, ou décochez « Inclure la liste des services ».",
                "No department list at this location: choose its .algosafe-services folder, or untick \"Include the department list\"."));
        if (Core.Services.ServiceDirectory.IsPinned(path, PinStore.Default())) return Core.Services.ServiceDirectory.LoadPinned(path, PinStore.Default());
        var d = Core.Services.ServiceDirectory.PinExplicit(path, PinStore.Default(), _servicesFingerprint.Text);
        Program.Log("Liste des services épinglée sur ce poste (empreinte saisie à la création du programme d'installation).");
        return d;
    }

    /// <summary>Résumé à afficher dans la fenêtre du parc.</summary>
    public string? Done { get; private set; }

    protected override bool Accept()
    {
        var target = _target.Text.Trim();
        if (target.Length == 0 || !Path.IsPathFullyQualified(target)) throw new ArgumentException(T("Choisissez un dossier.", "Choose a folder."));
        _services = VerifiedServices();
        if (File.Exists(Path.Combine(target, ScriptName))
            && MessageBox.Show(this, T("Ce dossier contient déjà un programme d'installation. Le remplacer ?", "This folder already contains an installation program. Replace it?"),
                               "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        Directory.CreateDirectory(target);
        var cli = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath!)!, Installer.CliExe);
        var withCli = File.Exists(cli) && Installer.FileVersion(cli) == new Version(Program.Version);
        // Copie avec barre de progression sur un fil à part : vers une clé USB, elle peut prendre une minute ou plus.
        var copies = new List<(string From, string To)> { (Environment.ProcessPath!, Path.Combine(target, Installer.AgentExe)) };
        if (withCli) copies.Add((cli, Path.Combine(target, Installer.CliExe)));
        WorkProgressForm.Run(this, T("Création du programme d'installation", "Creating the installation program"),
            T($"Copie du programme dans {target}…", $"Copying the program to {target}…"), f =>
            {
                var sizes = copies.Select(c => new FileInfo(c.From).Length).ToList();
                var counter = new Core.Text.ProgressCounter(f.Display, sizes.Sum(), items: 0);
                for (int i = 0; i < copies.Count; i++)
                {
                    counter.Begin(0, Path.GetFileName(copies[i].To), sizes[i], sizes[i]);
                    Core.Text.ProgressCopy.CopyFile(copies[i].From, copies[i].To, counter.Add);
                    counter.End();
                }
                counter.Finish(0);
                return true;
            });
        if (!withCli) File.Delete(Path.Combine(target, Installer.CliExe)); // une ancienne version ne doit pas rester à côté
        File.WriteAllText(Path.Combine(target, ScriptName), Script(), new System.Text.UTF8Encoding(false));
        Program.Log($"Programme d'installation des postes créé : {target} (agent {Program.Version}, parc {_fleet.Fingerprint[..16]}…, " +
                    (_services is null ? "sans liste des services)." : $"liste des services {Convert.ToHexString(_services.Versions[0].Hash())[..16]}…)."));
        Done = T($"Programme d'installation créé : {Path.Combine(target, ScriptName)}", $"Installation program created: {Path.Combine(target, ScriptName)}");
        MessageBox.Show(this, T($"Programme d'installation créé dans {target}.\n\nSur chaque poste, double-cliquez sur « {ScriptName} » (une seule fois par personne). " +
                                "Pour une nouvelle version, inutile de le refaire : les postes suivent les versions que vous validez.",
                                $"Installation program created in {target}.\n\nOn each PC, double-click \"{ScriptName}\" (once per person). " +
                                "For a new version there is no need to do it again: the PCs follow the versions you approve."),
            "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    internal string Script() => BuildScript(UncPath(_fleet.Path), _fleet.Fingerprint,
        _services is null ? null : UncPath(_services.Path), _services is null ? null : Convert.ToHexString(_services.Versions[0].Hash()),
        _desktop.Checked, Program.Version, DateTime.Now, Environment.UserName);

    /// <summary>Script cmd (ASCII hors emplacements, lu en UTF-8) : installe, puis affiche le détail seulement en cas d'échec.</summary>
    internal static string BuildScript(string fleetPath, string fleetFingerprint, string? servicesPath, string? servicesFingerprint,
                                       bool desktop, string version, DateTime when, string author)
    {
        string Q(string path) => "\"" + path.Replace("\"", "") + "\"";
        var args = $"installer --parc {Q(fleetPath)} --parc-empreinte {fleetFingerprint}";
        if (servicesPath is not null && servicesFingerprint is not null) args += $" --services {Q(servicesPath)} --empreinte {servicesFingerprint}";
        if (desktop) args += " --bureau oui";
        var lines = new List<string>
        {
            "@echo off",
            "chcp 65001 >nul",
            T("rem Algosafe : installe l'agent sur ce poste, relie aux reglages du parc.", "rem Algosafe: installs the agent on this PC, linked to the fleet settings."),
            T($"rem Genere le {when:dd/MM/yyyy HH:mm} par {author}, agent {version}. Aucun secret dans ce dossier.", $"rem Generated on {when:yyyy-MM-dd HH:mm} by {author}, agent {version}. No secret in this folder."),
            // Empreintes complètes dans le script lui-même : l'installation réussit même si ce poste n'atteint pas encore le
            // partage ; les réglages (et la liste) seront vérifiés contre elles dès qu'il l'atteindra (0.41.0).
            T($"rem Empreinte du parc : {fleetFingerprint}", $"rem Fleet fingerprint: {fleetFingerprint}"),
            "setlocal",
            "set \"LOG=%TEMP%\\algosafe-installation.txt\"",
            // Sans ce message, la fenêtre noire reste vide pendant la copie du programme et l'installation semble plantée.
            T("echo Installation d'Algosafe en cours, merci de patienter : cela peut prendre une minute...", "echo Installing Algosafe, please wait: this can take a minute..."),
            $"\"%~dp0{Installer.AgentExe}\" {args} > \"%LOG%\" 2>&1",
            "if errorlevel 1 goto echec",
            T("echo Algosafe est installe : son icone est pres de l'horloge.", "echo Algosafe is installed: its icon is next to the clock."),
            "timeout /t 5 >nul",
            "exit /b 0",
            ":echec",
            "type \"%LOG%\"",
            "echo.",
            T("echo Installation d'Algosafe impossible : detail ci-dessus, aussi dans %LOG%", "echo Algosafe could not be installed: details above, also in %LOG%"),
            "pause",
            "exit /b 1",
            "",
        };
        if (servicesFingerprint is not null)
            lines.Insert(lines.IndexOf("setlocal"), T($"rem Empreinte de la liste des services : {servicesFingerprint}", $"rem Department list fingerprint: {servicesFingerprint}"));
        return string.Join("\r\n", lines);
    }

    /// <summary>Lecteur réseau (P:\…) remplacé par son chemin \\serveur\partage : les autres postes n'ont pas forcément la même lettre.</summary>
    internal static string UncPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (root is not { Length: >= 2 } || root[1] != ':') return full;
        try
        {
            if (new DriveInfo(root).DriveType != DriveType.Network) return full;
            var sb = new System.Text.StringBuilder(1024);
            int len = sb.Capacity;
            if (WNetGetConnection(root[..2], sb, ref len) != 0) return full;
            return Path.Combine(sb.ToString(), full[root.Length..]);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return full; }
    }

    [System.Runtime.InteropServices.DllImport("mpr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int WNetGetConnection(string localName, System.Text.StringBuilder remoteName, ref int length);
}

/// <summary>Code de certification d'une personne déjà choisie : celui que son agent a affiché (16 caractères au moins).</summary>
internal sealed class CertifyCodeDialog : Form
{
    private readonly TextBox _code = new() { Width = 320, CharacterCasing = CharacterCasing.Upper };

    public CertifyCodeDialog(string person)
    {
        Text = T("Certifier une identité", "Certify an identity");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var ok = new Button { Text = T("Certifier", "Certify"), AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = T("Annuler", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(480, 0),
            Text = T($"Code de certification de {person}, tel que vous l'avez vu sur son poste (fin d'installation ou « Mon empreinte… ») ou qu'elle vous le lit de vive voix, au moins les 16 premiers caractères. Jamais par courriel.",
                     $"Certification code of {person}, as you saw it on their PC (end of setup or \"My fingerprint…\") or as they read it to you aloud, at least the first 16 characters. Never by email."),
        });
        layout.Controls.Add(_code);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public string Code => _code.Text;
}
