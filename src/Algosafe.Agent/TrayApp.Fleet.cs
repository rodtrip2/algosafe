using System.Diagnostics;
using System.Runtime.InteropServices;
using Algosafe.Core.Keys;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

// Parc et services : réglages imposés, création et gestion du parc, liste des services, certification, empreinte.
internal sealed partial class TrayApp
{
    private static string Imposed => T(" — imposé par l'installateur ou votre responsable", " — set by the installer or your manager");

    /// <summary>Épingles et emplacements comparés à ceux de l'installation pour tous les comptes (revue du 12/12, M3).</summary>
    private void CheckInstallPins()
    {
        var alerts = MachineInstall.CheckPins(_config, PinStore.Default(), _log);
        if (alerts.Count == 0) return;
        SaveConfig();
        foreach (var a in alerts)
            _ui.Post(_ => Announce(T("Algosafe — épingle remise", "Algosafe — pin put back"), a, ToolTipIcon.Warning, Program.OpenLog), null);
    }

    /// <summary>Annuaire et liste des services retenus pour chaque dossier relié.</summary>
    private List<(string?, string?)> RetainedPlaces() => _config.Folders.ToList().Select(f => (f.Directory, f.Services)).ToList();

    /// <summary>Annuaire déplacé (0.54.0) : les dossiers ouverts sont rouverts pour utiliser le nouvel emplacement.</summary>
    private void ReopenFolders()
    {
        List<FolderAgent> agents;
        lock (_agents) agents = _agents.ToList();
        foreach (var a in agents)
        {
            lock (_agents) if (!_agents.Remove(a)) continue;
            try { a.Dispose(); } catch (Exception ex) { _log("Arrêt avant réouverture : " + ex.Message); }
            try { StartAgent(a.Link); }
            catch (Exception ex)
            {
                _log($"[{a.Link.LocalName}] Réouverture après le déplacement de l'annuaire impossible : {ex}");
                Announce(T("Dossier non rouvert", "Folder not reopened"), T($"« {a.Link.LocalName} » ne s'est pas rouvert : {ex.Message}", $"\"{a.Link.LocalName}\" did not reopen: {ex.Message}"), ToolTipIcon.Warning, Program.OpenLog);
            }
        }
        Refresh();
    }

    /// <summary>
    /// Relit les réglages du parc (au démarrage, puis toutes les heures) et les applique aux dossiers ouverts :
    /// hors ligne interdit, mode parano imposé ou interdit, durée hors ligne maximale.
    /// </summary>
    private void ApplyFleet(bool refreshMenu = true)
    {
        try
        {
            bool offDomainBefore = PcIdentity.OffDomainAllowed;
            var othersBefore = Algosafe.Agent.FleetService.OtherFleets.Select(f => f.Fingerprint).ToHashSet();
            Algosafe.Agent.LicenceService.Restore();
            CheckInstallPins();
            var blockedBefore = Algosafe.Core.Sync.SecureFolder.WriteBlocked;
            var movedFrom = RetainedPlaces();
            var s = Algosafe.Agent.FleetService.Refresh(_config, _log);
            if (!movedFrom.SequenceEqual(RetainedPlaces())) _ui.Post(_ => ReopenFolders(), null);
            if (Algosafe.Core.Sync.SecureFolder.WriteBlocked is { } blockedNow && blockedNow != blockedBefore)
                _ui.Post(_ => Announce(T("Algosafe — lecture seule", "Algosafe — read-only"), blockedNow, ToolTipIcon.Warning, () => ShowSettings("organisation")), null);
            _fleet = s;
            _fleetRole = ComputeFleetRole();
            if (s.PostQuantum == true) _ui.Post(_ => PostQuantumService.Ensure(_config, _log), null);
            if (_fleetRole == FleetRole.Installer) _ui.Post(_ => OfferPostQuantum(), null);
            RefreshFolderIcons();
            RefreshShareRedirect();
            var fresh = Algosafe.Agent.FleetService.OtherFleets.Where(f => !othersBefore.Contains(f.Fingerprint)).ToList();
            if (_fleetRole == FleetRole.Installer && fresh.Count > 0)
                _ui.Post(_ => Announce(T("Algosafe — autre parc repéré", "Algosafe — another fleet found"),
                    T($"Un autre parc Algosafe a été repéré ({fresh[0].Path}). Voir « Gérer le parc… » pour le rattacher au vôtre.", $"Another Algosafe fleet was found ({fresh[0].Path}). See \"Manage the fleet…\" to merge it into yours."), ToolTipIcon.Info, ManageFleet), null);
            List<FolderAgent> agents;
            lock (_agents) agents = _agents.ToList();
            bool changed = false;
            foreach (var a in agents)
            {
                if (s.OfflineAllowed == false && a.KeepOffline) { a.KeepOffline = false; changed = true; }
                if (s.Paranoid is { } p && a.Link.Paranoid != p)
                {
                    a.Paranoid = p;
                    changed = true;
                    if (p) Task.Run(() => a.PurgePlainCopiesNow("réglages du parc"));
                }
            }
            if (Algosafe.Agent.FleetService.Apply(_config, s)) changed = true;
            if (Installer.IsInstalledCopy) Startup.ApplyAutoStart(); // lancement automatique imposé ou libéré par l'installateur
            if (changed)
            {
                SaveConfig();
                _log("[Parc] Réglages appliqués aux dossiers : " + s.Describe());
                foreach (var a in agents) Task.Run(a.SyncNow);
            }
            if (offDomainBefore != PcIdentity.OffDomainAllowed)
                _ui.Post(_ => Announce(T("Mode sans domaine", "No-domain mode"), T("L'installateur a changé le mode sans domaine : il s'appliquera au prochain démarrage de l'agent.", "The installer changed the no-domain mode: it will apply the next time the agent starts."), ToolTipIcon.Info), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _log("[Parc] " + ex.Message);
        }
        if (refreshMenu) _ui.Post(_ => Refresh(), null);
    }

    private FleetRole ComputeFleetRole()
    {
        if (_config.Folders.Count == 0 && _config.Fleet is null && _config.LastFleet is null) return FleetRole.None;
        if (Algosafe.Agent.FleetService.Identities(_config) is null) return FleetRole.None;
        var path = Algosafe.Agent.FleetService.PathFor(_config);
        var fleet = Algosafe.Agent.FleetService.Load(_config);
        if (fleet is not null) return fleet.Current.Installer(Algosafe.Agent.FleetService.CurrentSid(_config)) is not null ? FleetRole.Installer : FleetRole.None;
        return path is not null && !Algosafe.Core.Fleet.FleetDirectory.Exists(path) ? FleetRole.CanCreate : FleetRole.None;
    }

    private bool _postQuantumOffered; // invitation montrée une fois par lancement de l'agent au plus

    /// <summary>
    /// Parc créé avant 0.46.0, où rien n'est décidé pour la protection post-quantique (les parcs neufs l'ont d'emblée) :
    /// l'agent de l'installateur l'invite à l'activer, avec un bouton qui signe tout de suite la nouvelle version des
    /// réglages. « Plus tard » : nouvelle invitation dans 7 jours ; « Ne plus demander » : plus rien pour ce parc. Elle reste
    /// réglable à tout moment dans « Gérer le parc… », y compris pour la couper.
    /// </summary>
    private void OfferPostQuantum()
    {
        if (_postQuantumOffered || _fleetRole != FleetRole.Installer) return;
        if (_config.PostQuantumInviteAfter is { } after && DateTimeOffset.UtcNow < after) return;
        try
        {
            var fleet = Algosafe.Agent.FleetService.Load(_config);
            if (fleet is null || !Algosafe.Core.Fleet.FleetRules.PostQuantumUndecided(fleet.Current) || _config.PostQuantumInviteDeclined == fleet.Fingerprint) return;
            if (fleet.Current.Installer(Algosafe.Agent.FleetService.CurrentSid(_config)) is null) return;
            _postQuantumOffered = true;
            int old = Algosafe.Agent.FleetService.OlderThan(Algosafe.Agent.FleetService.Survey(_config, fleet), new Version(0, 31));
            var enable = new TaskDialogCommandLinkButton(T("Activer maintenant", "Turn it on now"),
                T("Signe tout de suite les réglages du parc avec « Protection post-quantique : Oui ». Chaque compte du domaine recevra une clé " +
                  "post-quantique et un code papier à garder ; les dossiers passent ensuite en post-quantique d'eux-mêmes.",
                  "Signs the fleet settings right away with \"Post-quantum protection: Yes\". Every domain account will get a post-quantum key " +
                  "and a paper code to keep; folders then switch to post-quantum on their own."));
            var later = new TaskDialogCommandLinkButton(T("Plus tard", "Later"), T("Nouvelle invitation dans 7 jours.", "Asked again in 7 days."));
            var never = new TaskDialogCommandLinkButton(T("Ne plus demander", "Don't ask again"),
                T("Vous pourrez l'activer à tout moment dans « Gérer le parc… » > Protection post-quantique.",
                  "You can turn it on at any time in \"Manage the fleet…\" > Post-quantum protection."));
            var page = new TaskDialogPage
            {
                Caption = "Algosafe",
                Heading = T("Activer la protection post-quantique du parc ?", "Turn on the fleet's post-quantum protection?"),
                Text = T("Les nouveaux parcs ont désormais la protection post-quantique d'emblée (clés hybrides recommandées par l'ANSSI). " +
                         "Votre parc a été créé avant : elle n'y est pas encore activée. Vous pourrez toujours la couper dans « Gérer le parc… ».",
                         "New fleets now get post-quantum protection from the start (hybrid keys recommended by ANSSI). " +
                         "Your fleet was created before: it is not turned on yet. You can always turn it off in \"Manage the fleet…\".")
                       + (old == 0 ? "" : T($"\n\nAttention : {old} poste(s) de ce parc ont un agent antérieur à 0.31.0. Ils refuseront ces réglages " +
                                            "(et les mises à jour que vous validez) tant qu'ils ne sont pas mis à jour : mieux vaut attendre.",
                                            $"\n\nWarning: {old} PC(s) in this fleet run an agent older than 0.31.0. They will refuse these settings " +
                                            "(and the updates you approve) until they are updated: better wait.")),
                Icon = new TaskDialogIcon(AppIcons.Main),
                AllowCancel = true,
                Buttons = { enable, later, never },
            };
            var choice = TaskDialog.ShowDialog(page, TaskDialogStartupLocation.CenterScreen);
            if (choice == never)
            {
                _config.PostQuantumInviteDeclined = fleet.Fingerprint;
                SaveConfig();
                return;
            }
            if (choice != enable)
            {
                _config.PostQuantumInviteAfter = DateTimeOffset.UtcNow.AddDays(7);
                SaveConfig();
                return;
            }
            var (installerKey, sid) = OpenInstallerKey(fleet.Current);
            using (installerKey)
            {
                var next = Algosafe.Core.Fleet.FleetRules.EnablePostQuantum(fleet.Current, installerKey, sid);
                fleet.Append(next);
                _log($"[Parc] Version {next.Sequence} : {next.Change}");
            }
            Announce(T("Protection post-quantique", "Post-quantum protection"), T("Protection post-quantique activée pour tout le parc. Les agents l'appliqueront dans l'heure.",
                "Post-quantum protection turned on for the whole fleet. The agents will apply it within the hour."), ToolTipIcon.Info, ManageFleet);
            Task.Run(() => ApplyFleet());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or ArgumentException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            _log("[Parc] Activation post-quantique : " + ex);
            MessageBox.Show(T("La protection post-quantique n'a pas pu être activée : ", "Post-quantum protection could not be turned on: ") + ex.Message
                + T("\n\nVous pouvez réessayer dans « Gérer le parc… ».", "\n\nYou can try again in \"Manage the fleet…\"."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Crée les réglages du parc : cette personne en devient le premier installateur.</summary>
    private void CreateFleet()
    {
        var identities = Algosafe.Agent.FleetService.Identities(_config);
        var path = Algosafe.Agent.FleetService.PathFor(_config);
        if (identities is null || path is null) return;
        if (RestoreFleet(identities, path)) return;
        if (MessageBox.Show(
                T("Devenir installateur du parc ?\n\n" +
                "• Vous pourrez imposer des réglages à tous les agents (mode sans domaine, hors ligne, mode parano, mises à jour), avec des exceptions par personne ;\n" +
                "• les nouvelles versions publiées sur GitHub vous seront annoncées, et celles que vous validez seront installées par tous les agents ;\n" +
                "• vous n'aurez accès à aucun dossier pour autant.\n\n" +
                "Chaque poste ne suit les réglages du parc qu'une fois leur empreinte saisie (assistant d'installation, « Réglages… » ou --parc-empreinte).\n\n" +
                $"Emplacement : {path}",
                "Become the fleet installer?\n\n" +
                "• You will be able to enforce settings on every agent (no-domain mode, offline, paranoid mode, updates), with exceptions per person;\n" +
                "• new versions published on GitHub will be announced to you, and those you approve will be installed by every agent;\n" +
                "• you will not get access to any folder.\n\n" +
                "Each PC follows the fleet settings only once their fingerprint is entered (setup wizard, \"Settings…\" or --parc-empreinte).\n\n" +
                $"Location: {path}"), T("Algosafe — installateur", "Algosafe — installer"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            var protector = PcIdentity.For(identities);
            identities.CreateOrRestore(protector);
            using var key = identities.OpenOwn(protector);
            var sid = protector.CurrentUserSid;
            var genesis = Algosafe.Core.Fleet.FleetRules.Create(key, sid, People.Name(sid));
            var fleet = Algosafe.Core.Fleet.FleetDirectory.Create(path, genesis, PinStore.Default());
            _log($"[Parc] Réglages du parc créés dans {path} ; installateur : {People.Name(sid)}.");
            using (var f = new FleetFingerprintDialog(fleet)) f.ShowDialog();
            ApplyFleet();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or System.Security.Cryptography.CryptographicException)
        {
            _log("[Parc] Création impossible : " + ex);
            MessageBox.Show(T("Les réglages du parc n'ont pas pu être créés : ", "The fleet settings could not be created: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Retient la liste des services vérifiée d'un dossier et son annuaire (0.20.0), pour les retrouver sans dossier relié.</summary>
    private void RememberServices(FolderAgent agent)
    {
        try
        {
            if (ShareLayout.Remember(_config, agent.ServicesPath, agent.Identities.Directory)) _ui.Post(_ => SaveConfig(), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { _log("[Services] Mémoire de la liste : " + ex.Message); }
    }

    /// <summary>
    /// « Services et responsables… » : liste des services du partage du premier dossier (rôles, membres, clés de récupération).
    /// Sans dossier relié (0.20.0) : la dernière liste vérifiée sur ce poste, sinon un dossier du partage à choisir.
    /// </summary>
    internal void ShowServices()
    {
        var a = _agents.FirstOrDefault();
        try
        {
            string path;
            IdentityStore store;
            if (a is not null)
            {
                path = ShareLayout.ServicesPath(_config, a.Link.SharePath);
                store = a.Identities;
                // Liste trouvée plus haut dans le partage : son empreinte d'abord (la fenêtre l'épinglerait sinon sans vérification).
                if (!ShareLayout.ServicesPathChosen(_config, a.Link.SharePath, path) && Algosafe.Core.Services.ServiceDirectory.Exists(path)
                    && !Algosafe.Core.Services.ServiceDirectory.IsPinned(path, PinStore.Default()) && !ServicesFingerprintDialog.Ask(path)) return;
            }
            else
            {
                var remembered = ShareLayout.RememberedServices(_config);
                if (remembered is null || !Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(remembered).TrimEnd('\\', '/'))))
                {
                    remembered = ChooseServicesLocation(remembered);
                    if (remembered is null) return;
                }
                path = remembered;
                if (Algosafe.Core.Services.ServiceDirectory.Exists(path) && !Algosafe.Core.Services.ServiceDirectory.IsPinned(path, PinStore.Default())
                    && !ServicesFingerprintDialog.Ask(path)) return;
                store = new IdentityStore(ShareLayout.DirectoryBeside(_config, path));
            }
            var mySid = PcIdentity.For(store).CurrentUserSid;
            Algosafe.Core.Fleet.FleetDirectory? fleet = null;
            try { fleet = Algosafe.Agent.FleetService.Load(_config); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Parc] " + ex.Message); }
            using var form = new ServicesForm(path, store, mySid, owner => RecoverFiles(owner), fleet);
            form.ShowDialog();
            if (ShareLayout.Remember(_config, form.ServicesPath, store.Directory)) SaveConfig();
            Task.Run(() => _agents.ForEach(x => x.SyncNow())); // nouvelles clés de récupération appliquées par les administrateurs
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.Text.Json.JsonException)
        {
            _log("[Services] " + ex);
            MessageBox.Show(T("Liste des services indisponible : ", "Department list unavailable: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Aucun dossier relié ni liste connue : le dossier du partage où se trouve (ou se trouvera) la liste des services.</summary>
    private static string? ChooseServicesLocation(string? previous)
    {
        MessageBox.Show(T("Aucun dossier n'est relié à ce poste. Choisissez le dossier du partage qui contient la liste des services " +
                          "(par exemple la racine du partage), ou celui où la créer.",
                          "No folder is linked to this PC. Choose the share folder that contains the department list " +
                          "(for example the root of the share), or the one where to create it."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        using var f = new FolderBrowserDialog { Description = T("Dossier du partage de la liste des services", "Share folder of the department list"), UseDescriptionForTitle = true };
        if (previous is not null) { try { f.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(previous).TrimEnd('\\', '/')) ?? ""; } catch (ArgumentException) { } }
        if (f.ShowDialog() != DialogResult.OK) return null;
        var chosen = f.SelectedPath.TrimEnd('\\', '/');
        return string.Equals(Path.GetFileName(chosen), Algosafe.Core.Services.ServiceDirectory.DefaultName, StringComparison.OrdinalIgnoreCase)
            ? chosen : Path.Combine(chosen, Algosafe.Core.Services.ServiceDirectory.DefaultName);
    }

    /// <summary>
    /// Réglages du parc supprimés du partage (avec les dossiers) alors que ce poste en garde une copie dont cette personne est
    /// installatrice (0.20.0) : propose de les remettre plutôt que d'en créer d'autres (nouvelle empreinte à ressaisir partout).
    /// Renvoie vrai si la question a été posée et traitée.
    /// </summary>
    private bool RestoreFleet(IdentityStore identities, string path)
    {
        var sid = PcIdentity.For(identities).CurrentUserSid;
        Algosafe.Core.Fleet.FleetDirectory.SavedFleet? saved;
        try { saved = Algosafe.Core.Fleet.FleetDirectory.SavedCopies(PinStore.Default()).FirstOrDefault(f => f.Latest.Installer(sid) is not null && f.Latest.MergedInto is null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        if (saved is null) return false;
        var answer = MessageBox.Show(
            T($"Ce poste garde une copie des réglages du parc dont vous êtes installateur (version {saved.Latest.Sequence}, {saved.Latest.Installers.Count} installateur(s)), " +
              $"mais ils ne sont plus sur le partage.\n\nLes remettre ici ({path}) ? Mêmes réglages, mêmes installateurs, même empreinte : les postes qui les suivaient les reconnaissent.\n\n" +
              "Non : créer de nouveaux réglages (nouvelle empreinte à saisir sur chaque poste).",
              $"This PC keeps a copy of the fleet settings you are an installer of (version {saved.Latest.Sequence}, {saved.Latest.Installers.Count} installer(s)), " +
              $"but they are no longer on the share.\n\nPut them back here ({path})? Same settings, same installers, same fingerprint: the PCs that followed them recognise them.\n\n" +
              "No: create new settings (new fingerprint to enter on every PC)."),
            T("Algosafe — réglages du parc", "Algosafe — fleet settings"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.No) return false;
        if (answer == DialogResult.Cancel) return true;
        try
        {
            var fleet = Algosafe.Core.Fleet.FleetDirectory.RestoreFromCopies(PinStore.Default(), saved, path);
            _log($"[Parc] Réglages du parc remis dans {path} (version {fleet.Current.Sequence}, copie de ce poste).");
            ApplyFleet();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            _log("[Parc] Remise impossible : " + ex);
            MessageBox.Show(T("Les réglages du parc n'ont pas pu être remis : ", "The fleet settings could not be put back: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        return true;
    }

    private void ManageFleet()
    {
        var identities = Algosafe.Agent.FleetService.Identities(_config);
        if (identities is null) return;
        try
        {
            var fleet = Algosafe.Agent.FleetService.Load(_config) ?? throw new InvalidOperationException(T("Réglages du parc introuvables.", "Fleet settings not found."));
            List<FolderAgent> agents;
            lock (_agents) agents = _agents.ToList();
            using var form = new FleetForm(fleet, identities, Algosafe.Agent.FleetService.Survey(_config, fleet), _config, OpenInstallerKey,
                agents.Select(a => a.ServicesRecord).FirstOrDefault(r => r is not null));
            form.ShowDialog();
            ApplyFleet();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _log("[Parc] " + ex);
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// Poste d'un parc, à la première ouverture après l'installation (puis à chaque nouvelle clé) : la clé de signature est
    /// créée dans l'annuaire du parc et son code de certification affiché, pour que l'installateur, présent, le note et
    /// certifie ensuite cette identité depuis « Gérer le parc… » (0.44.0). Rien n'est montré si elle est déjà certifiée.
    /// </summary>
    private void OfferCertificationCode()
    {
        _certificationPending = false;
        try
        {
            var fleet = Algosafe.Agent.FleetService.Load(_config);
            var store = Algosafe.Agent.FleetService.Identities(_config);
            if (fleet is null || store is null) return;
            if (!PcIdentity.HasOffDomainIdentity && !PcIdentity.IsDomainJoined()) return; // identité sans domaine pas encore créée : sa propre fenêtre s'en charge
            var protector = PcIdentity.For(store);
            var record = store.Find(protector.CurrentUserSid);
            if (record is null)
            {
                if (OffDomainIdentity.IsKeyId(protector.CurrentUserSid)) return;
                bool restored;
                (record, restored) = store.CreateOrRestore(protector);
                _log((restored ? "Clé de signature de ce compte remise (copie du poste) dans " : "Clé de signature créée dans ") + store.Directory);
                Algosafe.Agent.FleetService.RegisterInFleet(_config, fleet, _log); // sans attendre le prochain passage
            }
            // Comme « Mon empreinte » : la clé montrée est celle que ce poste sait ouvrir, pas seulement celle de l'annuaire.
            if (!OffDomainIdentity.IsKeyId(record.Sid)) { using var mine = store.OpenOwn(protector); }
            var fingerprint = FolderAccess.Fingerprint(record.PublicKey);
            if (_config.CertificationCodeShown == fingerprint) return;
            List<FolderAgent> agents;
            lock (_agents) agents = _agents.ToList();
            var trust = new CertificationTrust(fleet.Current, agents.Select(a => a.ServicesRecord).FirstOrDefault(r => r is not null));
            _config.CertificationCodeShown = fingerprint;
            SaveConfig();
            if (CertificateStore.For(store).Valid(record.Sid, record.PublicKey, trust) is not null) return;
            var who = People.Name(record.Sid);
            MessageBox.Show(T($"Code de certification de {who} :\n\n{fingerprint}\n\nMontrez-le à l'installateur s'il est là (il peut le noter ou le photographier), " +
                              "ou lisez-le de vive voix à votre responsable. Une fois votre identité certifiée, vos collègues du parc vous partageront des dossiers " +
                              "sans vous demander ce code. Il reste dans le menu de l'icône > « Mon empreinte… ». Ne l'envoyez pas par courriel.",
                              $"Certification code of {who}:\n\n{fingerprint}\n\nShow it to the installer if they are here (they can note it or take a photo), " +
                              "or read it aloud to your manager. Once your identity is certified, your colleagues in the fleet will share folders with you " +
                              "without asking for this code. It stays in the icon menu > \"My fingerprint…\". Do not send it by email."),
                T("Algosafe — code de certification", "Algosafe — certification code"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                       or ArgumentException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            _certificationPending = ex is IOException or UnauthorizedAccessException; // annuaire injoignable ou pas encore ouvert à ce compte
            _log("[Certification] Code non affiché : " + ex.Message);
        }
    }

    private bool _certificationPending;

    /// <summary>
    /// Inscription dans l'annuaire refusée faute de droits (0.52.0) : réessayée toutes les heures, pour que le poste
    /// apparaisse chez l'installateur dès que l'annuaire est ouvert à tous, sans attendre la prochaine ouverture de session.
    /// </summary>
    private void RetryCertificationCode() => _ui.Post(_ => { if (_certificationPending) OfferCertificationCode(); }, null);

    private void ShowMyFingerprint()
    {
        var store = _agents.Select(a => a.Identities).FirstOrDefault()
            ?? (_config.Directory is { } d ? new IdentityStore(d) : null)
            ?? Algosafe.Agent.FleetService.Identities(_config);
        if (store is null)
        {
            MessageBox.Show(T("Aucun dossier relié : votre clé sera créée lors de l'ajout de votre premier dossier, ou avec « algosafe identite creer --annuaire <annuaire du partage> ».", "No linked folder: your key will be created when you add your first folder, or with \"algosafe identite creer --annuaire <share directory>\"."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            var protector = PcIdentity.For(store);
            var record = store.Find(protector.CurrentUserSid);
            if (record is null && PcIdentity.HasOffDomainIdentity)
                throw new IOException(T("Votre fiche n'a pas pu être publiée dans l'annuaire du partage (droits d'écriture ?).", "Your record could not be published in the share directory (write rights?)."));
            if (record is null)
            {
                if (MessageBox.Show(T("Vous n'avez pas encore de clé de signature Algosafe. La créer maintenant ?", "You do not have an Algosafe signing key yet. Create it now?"), "Algosafe",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                bool restored;
                (record, restored) = store.CreateOrRestore(protector);
                _log((restored ? "Clé de signature de ce compte remise (copie du poste) dans " : "Clé de signature créée dans ") + store.Directory);
            }
            // Compte du domaine : la clé affichée est celle que ce poste sait ouvrir et a mémorisée, pas seulement celle de
            // l'annuaire (une fiche fabriquée afficherait sinon l'empreinte de son auteur, et la vérification de vive voix passerait).
            if (!OffDomainIdentity.IsKeyId(record.Sid)) { using var mine = store.OpenOwn(protector); }
            var who = record.Name is { } n ? $"{n} ({record.Sid})\n\n" : "";
            MessageBox.Show(T($"{who}Votre empreinte :\n\n{FolderAccess.Fingerprint(record.PublicKey)}\n\nLisez-la de vive voix (ou en face à face) à l'administrateur " +
                            "du dossier qui vous ajoute, ou à l'installateur du parc pour qu'il certifie votre identité une fois pour toutes. Ne l'envoyez pas par courriel.",
                            $"{who}Your fingerprint:\n\n{FolderAccess.Fingerprint(record.PublicKey)}\n\nRead it aloud (or face to face) to the administrator " +
                            "of the folder who adds you, or to the fleet installer so they certify your identity once and for all. Do not send it by email."), T("Algosafe — mon empreinte", "Algosafe — my fingerprint"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(T("Clé de signature indisponible : ", "Signing key unavailable: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
