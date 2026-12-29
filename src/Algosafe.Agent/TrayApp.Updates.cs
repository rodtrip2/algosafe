using System.Diagnostics;
using System.Runtime.InteropServices;
using Algosafe.Core.Keys;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

// Mises à jour : recherche, validation par l'installateur, annonce, installation ; sauvegarde et rapport.
internal sealed partial class TrayApp
{
    /// <summary>
    /// « Rechercher une mise à jour » : regarde le partage puis la page GitHub, et dit toujours ce qu'il en est (à jour,
    /// version trouvée, cause d'un échec). Une version annoncée a sa propre fenêtre ; une version installée redémarre l'agent.
    /// </summary>
    internal void CheckForUpdates()
    {
        if (ShowInstallInProgress()) return;
        Toast("Algosafe", T("Recherche d'une mise à jour…", "Checking for updates…"), ToolTipIcon.Info);
        Task.Run(async () =>
        {
            var lines = new List<string>();
            try
            {
                lines.Add(_updates.CheckNow());
                if (await _releases.CheckAsync(manual: true) is not { } github) return; // version annoncée : fenêtre d'annonce
                lines.Add(github);
            }
            catch (Exception ex)
            {
                _log("[Mises à jour] Recherche impossible : " + ex);
                lines.Add(T("Recherche impossible : ", "Check failed: ") + ex.Message);
            }
            var text = T($"Version installée : {UpdateService.Installed}.", $"Installed version: {UpdateService.Installed}.") + "\n\n" + string.Join("\n\n", lines);
            _ui.Post(_ => MessageBox.Show(text, T("Algosafe — mises à jour", "Algosafe — updates"), MessageBoxButtons.OK, MessageBoxIcon.Information), null);
        });
    }

    /// <summary>
    /// Clé d'installateur pour valider une version (0.36.3) : celle que les réglages du parc ont enregistrée pour cette
    /// personne, cherchée dans l'annuaire des réglages du parc puis dans ceux de chaque dossier ouvert. Avant, seul l'annuaire
    /// du premier dossier OUVERT était lu : si le premier dossier relié ne s'ouvrait pas (partage injoignable…), ou si
    /// l'annuaire d'un autre partage portait une autre clé, la validation était refusée (« signataire inconnu »).
    /// </summary>
    private (Algosafe.Core.Signing.SigningKey Key, string Sid) OpenInstallerKey() =>
        OpenInstallerKey(Algosafe.Agent.FleetService.Load(_config)?.Current
            ?? throw new InvalidOperationException(T("Réglages du parc introuvables : impossible de signer la validation.", "Fleet settings not found: cannot sign the approval.")));

    /// <summary>
    /// Même recherche pour chaque modification des réglages du parc (0.36.5) : « Gérer le parc » ne lisait que l'annuaire du
    /// premier dossier relié, et refusait tout (« Votre clé de signature n'est pas celle notée pour vous… ») quand la clé
    /// d'installateur était dans un autre annuaire.
    /// </summary>
    internal (Algosafe.Core.Signing.SigningKey Key, string Sid) OpenInstallerKey(Algosafe.Core.Fleet.FleetRecord fleet)
    {
        var stores = new List<IdentityStore>();
        if (Algosafe.Agent.FleetService.Identities(_config) is { } main) stores.Add(main);
        if ((_config.Directory ?? _config.LastDirectory) is { Length: > 0 } dir) stores.Add(new IdentityStore(dir));
        if (_config.LastDirectory is { Length: > 0 } last) stores.Add(new IdentityStore(last));
        lock (_agents) stores.AddRange(_agents.Select(a => a.Identities));
        foreach (var f in _config.Folders)
        {
            try { stores.Add(ShareLayout.Identities(_config, f.SharePath)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        // Annuaire d'à côté des réglages du parc et de leurs dossiers parents : celui où la clé d'installateur a été créée,
        // même si plus aucun dossier relié ne s'en sert (dossiers retirés puis nouvel annuaire ailleurs).
        try
        {
            for (var d = Algosafe.Agent.FleetService.PathFor(_config) is { } fp ? Path.GetDirectoryName(Path.GetFullPath(fp)) : null; d is not null; d = Path.GetDirectoryName(d))
            {
                var candidate = Path.Combine(d, Algosafe.Core.Files.TechnicalFolders.Directory);
                if (Directory.Exists(candidate)) stores.Add(new IdentityStore(candidate));
                if (Path.GetPathRoot(d) == d) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        var tried = new List<string>();
        string? sid = null;
        foreach (var store in stores.DistinctBy(x => Path.GetFullPath(x.Directory), StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var protector = PcIdentity.For(store);
                sid = protector.CurrentUserSid;
                var wanted = fleet.Installer(sid)?.SigningKey;
                if (wanted is null) continue;
                // Fiche actuelle d'une autre clé (ou absente) : copie de fiche gardée par ce poste (ancienne clé, annuaire recréé…).
                if (!(store.Find(sid)?.PublicKey is { } current && current.AsSpan().SequenceEqual(wanted))
                    && store.OpenSavedCopy(protector, wanted) is { } saved)
                {
                    _log($"[Parc] Clé d'installateur prise dans la copie de fiche gardée par ce poste ({FolderAccess.Fingerprint(wanted)}).");
                    return (saved, sid);
                }
                var key = store.OpenOwn(protector);
                if (key.PublicKey.AsSpan().SequenceEqual(wanted)) return (key, sid);
                tried.Add($"{store.Directory} : {FolderAccess.Fingerprint(key.PublicKey)}");
                key.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                           or System.Security.Cryptography.CryptographicException)
            {
                tried.Add($"{store.Directory} : {ex.Message}");
            }
        }
        var expected = sid is not null && fleet.Installer(sid) is { } me ? FolderAccess.Fingerprint(me.SigningKey) : null;
        _log("[Parc] Clé d'installateur introuvable. Attendue : " + (expected ?? "(compte absent des installateurs)") + ". Essayées : " + string.Join(" ; ", tried));
        throw new InvalidOperationException(expected is null
            ? T("Ce compte n'est pas installateur des réglages du parc épinglés : impossible de signer.", "This account is not an installer of the pinned fleet settings: cannot sign.")
            : T($"Votre clé de signature actuelle n'est pas celle enregistrée comme installateur dans les réglages du parc (empreinte attendue : {expected}). " +
                "Votre clé a sans doute été recréée (réinitialisation, autre poste ou autre annuaire). Un autre installateur peut vous retirer puis vous rajouter avec votre nouvelle empreinte ; " +
                "si vous êtes le seul, rattachez le poste à l'annuaire qui porte cette clé ou créez de nouveaux réglages du parc. Détail dans le journal.",
                $"Your current signing key is not the one registered as installer in the fleet settings (expected fingerprint: {expected}). " +
                "Your key was probably recreated (reset, other PC or other directory). Another installer can remove you and add you back with your new fingerprint; " +
                "if you are the only one, link this PC to the directory holding that key or create new fleet settings. Details in the log."));
    }

    /// <summary>Mise à jour installée : l'agent prévient, puis redémarre sur la nouvelle version.</summary>
    /// <summary>
    /// Nouvelle version sur la page GitHub : l'installateur la valide (déployée à tous les agents du partage, signée de sa
    /// clé), la remet à plus tard ou l'ignore. Sans réglages du parc, la validation installe sur ce poste seulement.
    /// </summary>
    private void AnnounceRelease(Algosafe.Core.Updates.PublishedRelease release, Algosafe.Core.Updates.UpdateManifest manifest, ReleaseWatcher.Role role)
    {
        if (ShowInstallInProgress()) return; // une installation est déjà en cours : on ne la relance pas
        var notes = release.Notes.Length > 1200 ? release.Notes[..1200] + "…" : release.Notes;
        // Sans clés de l'éditeur épinglées, rien ne prouve que la version vient de l'éditeur : on le dit.
        // Sa signature n'est vérifiée (ReleaseRelay.CheckAsync) que si ses clés de sécurité sont épinglées dans l'agent.
        var editor = UpdateService.Editor;
        bool signedByPublisher = editor is not null;
        notes += signedByPublisher
            ? T("\n\nSignée par l'éditeur avec sa clé de sécurité.", "\n\nSigned by the publisher with their security key.")
            : T("\n\nManifeste non signé par l'éditeur : vérifiez sur la page GitHub que cette version est attendue.", "\n\nManifest not signed by the publisher: check on the GitHub page that this version is expected.");
        var target = role == ReleaseWatcher.Role.Installer
            ? T("Oui : la valider et la déployer à tous les agents du parc (signée de votre clé d'installateur).", "Yes: approve it and deploy it to every agent in the fleet (signed with your installer key).")
            : T("Oui : l'installer sur ce PC.", "Yes: install it on this PC.");
        var answer = MessageBox.Show(
            T($"Algosafe {manifest.Version} est disponible (vous avez {UpdateService.Installed}).\n\n{notes}\n\n{target}\nNon : plus tard.\nAnnuler : ignorer cette version.", $"Algosafe {manifest.Version} is available (you have {UpdateService.Installed}).\n\n{notes}\n\n{target}\nNo: later.\nCancel: skip this version."),
            T("Algosafe — nouvelle version", "Algosafe — new version"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Cancel) { ReleaseWatcher.Ignore(manifest.Version); return; }
        if (answer != DialogResult.Yes) return;
        var progress = new UpdateProgressForm(manifest.Version);
        _installing = progress;
        progress.Step(T("Téléchargement depuis la page GitHub…", "Downloading from the GitHub page…"));
        progress.Show();
        void Ui(Action<UpdateProgressForm> act) => _ui.Post(_ => { if (!progress.IsDisposed) act(progress); }, null);
        Task.Run(async () =>
        {
            try
            {
                long shown = -1;
                var staged = await Algosafe.Core.Updates.ReleaseRelay.DownloadAsync(release, manifest, UpdateService.LocalStaging,
                    _releases.Download, (done, total) =>
                    {
                        // Au plus une mise à jour de la fenêtre par Mo reçu.
                        if (done != total && done - Interlocked.Read(ref shown) < 1048576) return;
                        Interlocked.Exchange(ref shown, done);
                        Ui(f => f.Bytes(done, total));
                    });
                if (role == ReleaseWatcher.Role.Self)
                {
                    Ui(f => f.Step(T("Installation sur ce poste…", "Installing on this PC…"), marquee: true));
                    _updates.InstallStaged(staged, manifest);
                    Ui(f => f.Done(T($"Version {manifest.Version} installée : Algosafe redémarre.", $"Version {manifest.Version} installed: Algosafe restarts."), ok: true));
                    return;
                }
                Ui(f => f.Step(T("Validation et dépôt sur le partage…", "Approving and putting it on the share…"), marquee: true));
                var (installerKey, signer) = OpenInstallerKey();
                using var key = installerKey;
                var endorsed = Algosafe.Core.Updates.ReleaseRelay.Endorse(manifest, key, People.Name(signer));
                var trusted = _updates.Trusted();
                // Le manifeste de la CI et la signature de l'éditeur sont déposés à côté : les agents vérifient les deux signatures.
                var proof = editor is null ? null : await Algosafe.Core.Updates.ReleaseRelay.DownloadEditorProof(release, _releases.Download);
                var pruned = Algosafe.Core.Updates.ReleaseRelay.Deploy(staged, endorsed, trusted, _updates.UpdatesDir, editor, proof);
                _log($"[Versions GitHub] Version {manifest.Version} validée et déployée dans {_updates.UpdatesDir}.");
                if (pruned.Count > 0) _log($"[Versions GitHub] Anciennes versions effacées du partage : {string.Join(", ", pruned)}.");
                // Ce poste aussi : s'il n'installe pas la version (refus, erreur), l'installateur doit le savoir.
                Ui(f => f.Step(T("Installation sur ce poste…", "Installing on this PC…"), marquee: true));
                var here = _updates.CheckNow();
                _log("[Versions GitHub] Ce poste : " + here);
                var deployed = T($"Version {manifest.Version} déployée : les agents du partage l'installeront dans l'heure.", $"Version {manifest.Version} deployed: the agents on the share will install it within the hour.");
                Ui(f => f.Done(UpdateService.Installed >= manifest.ParsedVersion
                    ? deployed + T(" Ce poste l'a installée : Algosafe redémarre.", " This PC installed it: Algosafe restarts.")
                    : deployed + T(" Ce poste ne l'a pas encore installée : ", " This PC has not installed it yet: ") + here, ok: UpdateService.Installed >= manifest.ParsedVersion));
            }
            catch (Exception ex)
            {
                // Toute erreur est montrée : une exception non prévue laissait la fenêtre se fermer sans rien installer ni rien dire.
                _log("[Versions GitHub] Installation impossible : " + ex);
                Ui(f => f.Done(T("La version n'a pas pu être installée : ", "The version could not be installed: ") + ex.Message, ok: false));
            }
            finally
            {
                _ui.Post(_ => { if (ReferenceEquals(_installing, progress)) _installing = null; }, null);
            }
        });
    }

    /// <summary>Fenêtre de la sauvegarde demandée (une seule à la fois), remontrée si on redemande.</summary>
    private WorkProgressForm? _backupWindow;

    /// <summary>
    /// « Sauvegarder maintenant » : fenêtre d'avancement (dossier en cours, octets, temps restant), qu'on peut masquer ;
    /// le résultat arrive ensuite en bulle comme pour la sauvegarde automatique.
    /// </summary>
    internal void BackupNow(bool force = false)
    {
        if (_backupWindow is { IsDisposed: false } open) { open.Show(); open.Activate(); return; }
        if (_backup.Running)
        {
            Toast(T("Sauvegarde Algosafe", "Algosafe backup"), T("Une sauvegarde est déjà en cours.", "A backup is already running."), ToolTipIcon.Info);
            return;
        }
        if (!_backup.DiskReady) { Task.Run(() => _backup.RunNow(force: force)); return; } // explique pourquoi (aucun disque, disque débranché)
        _backupWindow = WorkProgressForm.Start(T("Sauvegarde Algosafe", "Algosafe backup"),
            T($"Copie de vos dossiers chiffrés sur {_config.Backup}. Vous pouvez masquer cette fenêtre : la sauvegarde continue.",
              $"Copying your encrypted folders to {_config.Backup}. You can hide this window: the backup goes on."),
            f => _backup.RunNow(force: force, progress: f.Display, step: f.Display.Step),
            error =>
            {
                _backupWindow = null;
                if (error is not null) _log("[Sauvegarde] " + error);
            });
    }

    /// <summary>Installation d'une version GitHub en cours (une seule à la fois) : sa fenêtre d'avancement.</summary>
    private UpdateProgressForm? _installing;

    /// <summary>Vrai (et la fenêtre d'avancement est remontrée) si une installation est déjà en cours.</summary>
    private bool ShowInstallInProgress()
    {
        if (_installing is not { IsDisposed: false } f) return false;
        f.Show();
        f.Activate();
        return true;
    }

    private void Updated(Algosafe.Core.Updates.UpdateManifest m)
    {
        Toast(T("Algosafe mis à jour", "Algosafe updated"), T($"Version {m.Version} installée. {m.Notes}", $"Version {m.Version} installed. {m.Notes}").Trim(), ToolTipIcon.Info);
        _log($"Redémarrage sur la version {m.Version}.");
        UpdateService.Restart();
        Dispose();
        Application.Exit();
    }

    private void CreateReport()
    {
        try
        {
            var zip = WorkProgressForm.Run(null, T("Rapport de diagnostic", "Diagnostic report"), null, _ => DiagnosticReport.Create(_config, Program.LogFile), quick: true);
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{zip}\"");
            Toast("Algosafe", T("Rapport créé sur le Bureau. Noms de fichiers, chemins et comptes y sont masqués : vous pouvez l'envoyer.", "Report created on the Desktop. File names, paths and accounts are masked: you can send it."), ToolTipIcon.Info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(T("Rapport impossible : ", "Report failed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
