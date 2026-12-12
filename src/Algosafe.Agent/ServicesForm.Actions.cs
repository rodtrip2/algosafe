using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

// Actions de la fenêtre « Services et responsables » : emplacement de la liste, copies, services, pôles, membres, passation, clé de dernier recours.
internal sealed partial class ServicesForm
{
    /// <summary>« Changer de responsable… » depuis l'arborescence : service, pôle ou responsable des services sélectionné.</summary>
    private void ChangeFromTree()
    {
        if (Listing is not { } l) return;
        switch (TreeSelection)
        {
            case { Kind: "service" or "member", Name: { } service }:
                _list.SelectedIndex = l.Services.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => s.Name).ToList().IndexOf(service);
                ChangeCadre();
                break;
            case { Kind: "polegroup", Name: { } pole }:
                if (!IsPole) { SetStatus(T("Seul le responsable des services change le responsable d'un pôle.", "Only the departments manager changes a pole's manager."), error: true); return; }
                _poles.SelectedIndex = l.PoleList.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p => p.Name).ToList().IndexOf(pole);
                ChangePoleManager();
                break;
            case { Kind: "pole" }:
                if (!IsPole) { SetStatus(T("Seul le responsable des services transmet son rôle.", "Only the departments manager hands over the role."), error: true); return; }
                HandOver();
                break;
            default:
                SetStatus(T("Choisissez un responsable, un pôle ou un service dans l'arborescence.", "Choose a manager, a pole or a department in the tree."), error: true);
                break;
        }
    }

    private void MembersFromTree()
    {
        if (Listing is not { } l || TreeSelection is not { Kind: "service" or "member", Name: { } service })
        {
            SetStatus(T("Choisissez un service dans l'arborescence.", "Choose a department in the tree."), error: true);
            return;
        }
        _list.SelectedIndex = l.Services.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => s.Name).ToList().IndexOf(service);
        Members();
    }

    /// <summary>Copies de listes gardées par ce poste (liste supprimée du partage) ; vide en cas d'erreur de lecture.</summary>
    private static IReadOnlyList<ServiceDirectory.SavedList> SavedLists()
    {
        try { return ServiceDirectory.SavedCopies(PinStore.Default()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Racine d'un partage réseau (\\serveur\partage), ou null pour un chemin local.</summary>
    internal static string? ShareRoot(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return full.StartsWith(@"\\", StringComparison.Ordinal) && Path.GetPathRoot(full) is { Length: > 2 } root ? root.TrimEnd('\\') : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>
    /// Carte « Emplacement de la liste » (avant sa création) : où elle sera créée, et le conseil de la mettre à la racine du
    /// partage, à l'écart des dossiers, pour qu'aucune suppression de dossier ne l'emporte.
    /// </summary>
    private FlowLayoutPanel LocationCard(int width)
    {
        var card = Theme.Card(T("Emplacement de la liste", "Location of the list"), width + S(28),
            Theme.Label(_path, font: Theme.Bold, maxWidth: width),
            Theme.Label(T("Conseil : mettez la liste des services (et l'annuaire des clés, qui la suit) à la racine du partage, à l'écart des dossiers chiffrés. " +
                          "Les postes la cherchent dans tous les dossiers parents : elle sert à tous les dossiers du partage, et supprimer des dossiers ne la touche pas.",
                          "Tip: put the department list (and the key directory, which follows it) at the root of the share, away from the encrypted folders. " +
                          "PCs look for it in every parent folder: it serves every folder of the share, and deleting folders does not touch it."), Theme.Muted, maxWidth: width));
        var buttons = new List<Control>();
        if (ShareRoot(_path) is { } root && !string.Equals(Path.GetDirectoryName(Path.GetFullPath(_path).TrimEnd('\\')), root, StringComparison.OrdinalIgnoreCase))
            buttons.Add(Theme.Button(T("À la racine du partage", "At the root of the share"), () => MoveTo(Path.Combine(root, ServiceDirectory.DefaultName))));
        buttons.Add(Theme.Button(T("Changer d'emplacement…", "Change location…"), () => { if (ChooseLocation() is { } p) MoveTo(p); }));
        card.Controls.Add(Theme.Row([.. buttons]));
        return card;
    }

    /// <summary>Nouvel emplacement de la liste à créer (ou déjà là : elle est alors ouverte, après vérification de son empreinte).</summary>
    private void MoveTo(string path)
    {
        if (ServiceDirectory.Exists(path) && !ServiceDirectory.IsPinned(path, PinStore.Default()) && !ServicesFingerprintDialog.Ask(path)) return;
        _path = path;
        try { Reload("general"); SetStatus(T("Emplacement de la liste : ", "List location: ") + path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { SetStatus(ex.Message, error: true); }
    }

    /// <summary>Dossier du partage où mettre la liste (son dossier .algosafe-services y sera créé).</summary>
    private string? ChooseLocation()
    {
        using var f = new FolderBrowserDialog { Description = T("Dossier du partage où mettre la liste des services", "Share folder where to put the department list"), UseDescriptionForTitle = true };
        try { f.InitialDirectory = ShareRoot(_path) ?? Path.GetDirectoryName(Path.GetFullPath(_path).TrimEnd('\\')) ?? ""; } catch (ArgumentException) { }
        if (f.ShowDialog(this) != DialogResult.OK) return null;
        var chosen = f.SelectedPath.TrimEnd('\\', '/');
        return string.Equals(Path.GetFileName(chosen), ServiceDirectory.DefaultName, StringComparison.OrdinalIgnoreCase) ? chosen : Path.Combine(chosen, ServiceDirectory.DefaultName);
    }

    /// <summary>Remet la liste gardée par ce poste à <paramref name="path"/> (toutes ses versions, revérifiées).</summary>
    private void Restore(ServiceDirectory.SavedList copy, string path)
    {
        try
        {
            var restored = ServiceDirectory.RestoreFromCopies(PinStore.Default(), copy, path);
            _path = path;
            Program.Log($"[Services] Liste des services remise dans {path} (version {restored.Current.Sequence}, copie de ce poste).");
            Reload("general");
            SetStatus(T($"Liste des services remise (version {restored.Current.Sequence}). Les postes la retrouvent dans les dossiers parents de leurs dossiers.",
                        $"Department list put back (version {restored.Current.Sequence}). PCs find it in the parent folders of their folders."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log("[Services] Remise de la liste : " + ex);
            SetStatus(ex.Message, error: true);
        }
    }

    /// <summary>Nom de l'organisation (0.23.0), signé dans la liste par le responsable des services.</summary>
    private void NameOrganisation()
    {
        using var dlg = new OrganisationNameDialog(Listing?.Organisation);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Sign(dlg.Name is null ? T("Nom de l'organisation retiré.", "Organisation name removed.") : T($"Organisation nommée « {dlg.Name} ». Les agents antérieurs à 0.23.0 refusent cette version : mettez les postes à jour.", $"Organisation named \"{dlg.Name}\". Agents older than 0.23.0 refuse this version: update the PCs."),
            l => ServiceRules.SetOrganisation(l, dlg.Name), "general");
    }

    /// <summary>
    /// Règle « comptes du domaine seulement » (0.24.0) : le domaine est celui du responsable des services, sur un poste du
    /// domaine. Les membres hors domaine des dossiers des services sont retirés après un préavis de 14 jours.
    /// </summary>
    private void DomainOnly()
    {
        if (Listing is not { } l) return;
        if (l.DomainOnly is not null)
        {
            if (MessageBox.Show(this, T("Autoriser de nouveau tous les comptes dans les dossiers des services (selon les réglages du parc) ?", "Allow all accounts again in the departments' folders (depending on the fleet settings)?"),
                    "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Sign(T("Tous les comptes sont de nouveau autorisés.", "All accounts are allowed again."), x => ServiceRules.SetDomainOnly(x, null), "general");
            return;
        }
        var domain = DomainAccounts.DomainOf(_mySid);
        if (!PcIdentity.IsDomainJoined() || domain is null)
        {
            SetStatus(T("Posez cette règle depuis un poste du domaine, avec votre compte du domaine.", "Set this rule from a PC of the domain, with your domain account."), error: true);
            return;
        }
        var outside = ServiceRules.OutsideDomain(l, domain);
        if (outside.Count > 0)
        {
            SetStatus(T($"Ces comptes de la liste des services ne sont pas du domaine : {string.Join(", ", outside.Select(People.Name))}. Retirez-les ou remplacez-les d'abord.",
                $"These accounts of the department list are not domain accounts: {string.Join(", ", outside.Select(People.Name))}. Remove or replace them first."), error: true);
            return;
        }
        if (MessageBox.Show(this, T($"N'autoriser que les comptes du domaine {domain} dans les dossiers des services ?\n\n" +
                "• Les comptes locaux, ceux d'un autre domaine et les personnes sans domaine ne pourront plus y être ajoutés, depuis aucun poste.\n" +
                "• Ceux qui en sont déjà membres seront retirés dans 14 jours ; les administrateurs des dossiers sont prévenus chaque jour d'ici là.\n" +
                "• Les dossiers personnels restent réglés par le parc (« Personnes sans domaine »).\n" +
                "• Les agents antérieurs à 0.24.0 refuseront cette version de la liste : mettez les postes à jour.",
                $"Only allow accounts of the {domain} domain in the departments' folders?\n\n" +
                "• Local accounts, accounts of another domain and people without a domain can no longer be added, from any PC.\n" +
                "• Those who are already members will be removed in 14 days; folder administrators are warned every day until then.\n" +
                "• Personal folders stay governed by the fleet (\"People without a domain\").\n" +
                "• Agents older than 0.24.0 will refuse this version of the list: update the PCs."),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Sign(T($"Comptes du domaine {domain} seulement. Les agents antérieurs à 0.24.0 refusent cette version : mettez les postes à jour.", $"Accounts of the {domain} domain only. Agents older than 0.24.0 refuse this version: update the PCs."),
            x => ServiceRules.SetDomainOnly(x, domain), "general");
    }

    /// <summary>Signe et ajoute la version suivante, préparée sur la liste relue du partage.</summary>
    private void Sign(string done, Func<ServiceListRecord, ServiceListRecord> edit, string? keep = null) => Guarded(done, () =>
    {
        var services = ServiceDirectory.LoadPinned(_path, PinStore.Default());
        var protector = PcIdentity.For(_store);
        using var key = OpenMine(protector);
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
