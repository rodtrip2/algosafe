using System.Diagnostics;
using System.Runtime.InteropServices;
using Algosafe.Core.Keys;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

// Réglages, clés, réinitialisation, récupération des fichiers et des dossiers, réglages itinérants.
internal sealed partial class TrayApp
{
    /// <summary>« Réglages… » : fenêtre à sections ; chaque changement s'applique tout de suite à l'agent en cours.</summary>
    internal void ShowSettings(string? section = null)
    {
        List<FolderAgent> Agents() { lock (_agents) return _agents.ToList(); }
        using var form = new SettingsForm(_config, new SettingsActions
        {
            FolderIcons = RefreshFolderIcons,
            TrayIcon = Refresh,
            ShareRedirect = RefreshShareRedirect,
            Fleet = () => Task.Run(() => ApplyFleet()),
            BackupNow = () => BackupNow(),
            Services = ShowServices,
            ServerNames = ReplaceServerAddresses,
            Folders = () => Agents().Select(a => (a.LocalPath, a.Link.SharePath)).ToList(),
            Protector = () => Agents().FirstOrDefault()?.Protector,
            Reset = ResetSettings,
        }, section);
        form.ShowDialog();
        PublishSoon(); // préférences changées : elles suivent la personne sur ses autres postes
        if (_restartAfterReset)
        {
            UpdateService.Restart(); // l'agent repart de zéro : listes, parc et identité relus
            Dispose();
            Application.Exit();
            return;
        }
        Refresh();
    }

    private bool _restartAfterReset;

    /// <summary>« Mes clés… » (0.22.0) : clés possédées, export individuel ou complet, remise de sa clé de signature.</summary>
    /// <summary>Codes que la personne peut essayer sur ce poste (0.50.0) : clés de récupération trouvées, dossiers personnels, identité.</summary>
    private List<CodeTarget> CodeTargets()
    {
        var targets = new List<CodeTarget>();
        try
        {
            foreach (var (path, key) in KeyInventory.FindRecoveryFiles(KeyInventory.DefaultSearchFolders([])))
                targets.Add(new CodeTarget(Algosafe.Core.Recovery.CodeChecks.IdOf(key), T($"Clé de récupération « {key.Label} » ({Path.GetFileName(path)})", $"Recovery key \"{key.Label}\" ({Path.GetFileName(path)})"),
                    code => Algosafe.Core.Recovery.CodeChecks.TestRecoveryKey(key, code)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("[Codes] " + ex.Message); }
        List<FolderAgent> agents;
        lock (_agents) agents = _agents.ToList();
        foreach (var a in agents)
        {
            var share = a.Link.SharePath;
            try
            {
                if (a.Link.FolderId is not { } id || !File.Exists(Algosafe.Core.Recovery.PersonalFolder.PrivatePath(share))) continue;
                targets.Add(new CodeTarget("personnel:" + id, T($"Code personnel du dossier « {a.Name} »", $"Personal code of folder \"{a.Name}\""),
                    code => Algosafe.Core.Recovery.CodeChecks.TestRecoveryKey(Algosafe.Core.Recovery.PersonalFolder.LoadPrivate(share), code)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (PcIdentity.HasOffDomainIdentity)
        {
            try
            {
                var sid = Algosafe.Agent.FleetService.CurrentSid(_config);
                if (Algosafe.Agent.FleetService.Identities(_config)?.Find(sid) is { Backup: not null } record)
                    targets.Add(new CodeTarget("identite:" + sid, T("Code papier de mon identité Algosafe (poste hors domaine)", "Paper code of my Algosafe identity (PC outside a domain)"),
                        code => OffDomainIdentity.CheckPaperCode(record, code)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Codes] " + ex.Message); }
        }
        return targets;
    }

    private static string CodeChecksPath => Algosafe.Core.Recovery.CodeChecks.DefaultPath(AgentConfig.AppData);

    internal void TestCodes()
    {
        var path = CodeChecksPath;
        using var dlg = new TestCodesDialog(CodeTargets(), Algosafe.Core.Recovery.CodeChecks.Load(path), path);
        dlg.ShowDialog();
    }

    /// <summary>Rappel, au plus une fois par semaine, d'essayer les codes jamais essayés ou essayés il y a plus d'un an.</summary>
    private void RemindCodes()
    {
        try
        {
            var path = CodeChecksPath;
            var checks = Algosafe.Core.Recovery.CodeChecks.Load(path);
            var ids = CodeTargets().Select(t => t.Id).ToList();
            bool remind = checks.RemindNow(ids, DateTimeOffset.UtcNow);
            checks.Save(path);
            if (!remind) return;
            _ui.Post(_ => Announce(T("Testez vos codes de récupération", "Test your recovery codes"),
                T("Un code papier faux ou perdu ne se découvre que le jour où l'on en a besoin. Menu Algosafe > « Tester mes codes de récupération… » (une minute, rien n'est modifié).",
                  "A wrong or lost paper code is only discovered on the day you need it. Algosafe menu > \"Test my recovery codes…\" (one minute, nothing is changed)."),
                ToolTipIcon.Info, TestCodes), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("[Codes] " + ex.Message); }
    }

    internal void ShowKeys()
    {
        var store = Algosafe.Agent.FleetService.Identities(_config);
        var sid = Algosafe.Agent.FleetService.CurrentSid(_config);
        var first = _agents.FirstOrDefault();
        var listPath = first is not null ? ShareLayout.ServicesPath(_config, first.Link.SharePath) : ShareLayout.RememberedServices(_config);
        IReadOnlyList<OwnedKey> Gather(IReadOnlyList<string> extra)
        {
            Algosafe.Core.Services.ServiceListRecord? list = null;
            Algosafe.Core.Fleet.FleetRecord? fleet = null;
            try
            {
                if (listPath is not null && Algosafe.Core.Services.ServiceDirectory.Exists(listPath) && Algosafe.Core.Services.ServiceDirectory.IsPinned(listPath, PinStore.Default()))
                    list = Algosafe.Core.Services.ServiceDirectory.LoadPinned(listPath, PinStore.Default()).Current;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Clés] " + ex.Message); }
            try { fleet = Algosafe.Agent.FleetService.Load(_config)?.Current; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Clés] " + ex.Message); }
            return KeyInventory.Gather(store, sid, list, fleet, PcIdentity.HasOffDomainIdentity ? PcIdentity.DefaultFile : null, KeyInventory.DefaultSearchFolders(extra));
        }
        using var form = new KeysForm(Gather, store);
        form.ShowDialog();
    }

    /// <summary>
    /// « Réinitialiser les réglages… » (0.21.0) : ce poste oublie liste des services, parc et empreintes ; au choix, la liste et
    /// le parc du partage sont mis de côté (par leur responsable / installateur) et la clé de signature de la personne est effacée.
    /// </summary>
    private bool ResetSettings(IWin32Window owner)
    {
        var store = Algosafe.Agent.FleetService.Identities(_config);
        string sid = Algosafe.Agent.FleetService.CurrentSid(_config);
        var first = _agents.FirstOrDefault();
        var listPath = first is not null ? ShareLayout.ServicesPath(_config, first.Link.SharePath) : ShareLayout.RememberedServices(_config);
        bool canList = false;
        try
        {
            if (listPath is not null && Algosafe.Core.Services.ServiceDirectory.Exists(listPath))
                canList = Algosafe.Core.Services.ServiceDirectory.IsPinned(listPath, PinStore.Default())
                          && Algosafe.Core.Services.ServiceDirectory.LoadPinned(listPath, PinStore.Default()).Current.PoleSid == sid;
            else listPath = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Réinitialisation] " + ex.Message); }
        Algosafe.Core.Fleet.FleetDirectory? fleet = null;
        try { fleet = Algosafe.Agent.FleetService.Load(_config); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Réinitialisation] " + ex.Message); }

        using var dlg = new ResetDialog(listPath, canList, fleet?.Path, fleet?.Current.Installer(sid) is not null, _config.Folders.Count);
        if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
        var now = DateTime.Now;
        var done = new List<string>();
        try
        {
            if (dlg.SetAsideList && Algosafe.Core.Services.OrganisationReset.SetAside(listPath!, now) is { } l)
                done.Add(T($"Liste des services mise de côté : {l}", $"Department list set aside: {l}"));
            if (dlg.SetAsideFleet && Algosafe.Core.Services.OrganisationReset.SetAside(fleet!.Path, now) is { } f)
                done.Add(T($"Réglages du parc mis de côté : {f}", $"Fleet settings set aside: {f}"));
            _config.Services = null;
            _config.LastServices = null;
            _config.Fleet = null;
            _config.LastFleet = null;
            foreach (var link in _config.Folders) link.Services = null;
            SaveConfig();
            Algosafe.Core.Fleet.FleetCache.Write(Algosafe.Core.Fleet.FleetSettings.None);
            if (Algosafe.Core.Services.OrganisationReset.ArchivePins(PinStore.Default(), now) is { } archive)
                done.Add(T($"Mémoire de ce poste rangée dans {archive}", $"This PC's memory stored in {archive}"));
            if (dlg.EraseKey)
            {
                if (PcIdentity.HasOffDomainIdentity)
                {
                    File.Delete(PcIdentity.DefaultFile);
                    PcIdentity.Forget();
                }
                // Même fiche inscrite aussi dans l'annuaire du parc (0.52.2) : effacée avec elle, sinon la nouvelle clé y serait refusée.
                bool erased = false;
                if (fleet is not null && store?.Find(sid) is { } mine && new IdentityStore(Algosafe.Agent.FleetService.FleetIdentitiesPath(fleet.Path)!) is var beside
                    && beside.Find(sid) is { } copy && copy.PublicKey.AsSpan().SequenceEqual(mine.PublicKey)) erased = beside.DeleteOwn(sid);
                erased |= store?.DeleteOwn(sid) == true; // souvent le même annuaire : la fiche vient alors d'être effacée
                new OwnIdentityGuard(PinStore.Default()).Forget(sid);
                done.Add(erased ? T("Votre clé de signature est effacée : une nouvelle sera créée.", "Your signing key is erased: a new one will be created.")
                                : T("Copies de votre clé effacées sur ce poste (aucune fiche trouvée dans l'annuaire).", "Copies of your key erased on this PC (no record found in the directory)."));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            _log("[Réinitialisation] " + ex);
            MessageBox.Show(owner, T("Réinitialisation interrompue : ", "Reset interrupted: ") + ex.Message + (done.Count > 0 ? "\n\n" + T("Déjà fait :\n", "Already done:\n") + string.Join("\n", done) : ""),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        _log("[Réinitialisation] " + (done.Count == 0 ? "réglages oubliés sur ce poste" : string.Join(" ; ", done)));
        MessageBox.Show(owner, T("Réglages réinitialisés. L'agent va redémarrer.\n\n", "Settings reset. The agent will restart.\n\n") + string.Join("\n", done.Select(x => "• " + x)),
            "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        _restartAfterReset = true;
        return true;
    }

    /// <summary>« Récupérer des fichiers… » : clé de récupération ou code personnel, pour un dossier dont on n'est pas membre.</summary>
    internal void RecoverFiles(IWin32Window? owner = null)
    {
        string? share;
        lock (_agents) share = _agents.FirstOrDefault()?.Link.SharePath;
        RecoveryFiles.Run(owner, _config, share is null ? null : ShareLayout.Parent(share));
    }

    private void SaveConfig()
    {
        try { _config.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Réglages non enregistrés : " + ex.Message); }
        PublishSoon();
    }

    // ---------- Réglages qui suivent la personne (0.32.0) ----------

    private System.Threading.Timer? _roamingTimer;

    private bool _recovering;

    /// <summary>Publie, quelques secondes après le dernier changement, les dossiers et préférences de ce poste dans l'annuaire.</summary>
    private void PublishSoon()
    {
        if (_disposed) return;
        var timer = _roamingTimer ??= new System.Threading.Timer(_ =>
        {
            try { RoamingSettings.Publish(_config, _log); }
            catch (Exception ex) { _log("Réglages personnels non enregistrés : " + ex.Message); } // liste modifiée pendant la lecture… : au prochain passage
        });
        try { timer.Change(TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Dossiers de vos autres postes pas encore reliés ici : proposés une fois (fenêtre sur un nouveau poste, bulle sinon).
    /// </summary>
    private void CheckRoaming(bool dialog)
    {
        Task.Run(() =>
        {
            List<Core.Settings.PcSettings> pcs;
            try { pcs = RoamingSettings.ReadAll(_config, _log); }
            catch (Exception ex) { _log("Réglages personnels : " + ex.Message); return; }
            var missing = RoamingSettings.Missing(_config, pcs);
            if (missing.Count == 0) return;
            var key = RoamingSettings.OfferKey(missing);
            if (key == _config.RoamingOffered) return;
            _ui.Post(_ =>
            {
                if (_disposed || _recovering) return;
                _config.RoamingOffered = key;
                SaveConfig();
                if (dialog) RecoverFolders(pcs);
                else Announce(T("Dossiers de vos autres postes", "Folders from your other PCs"),
                    T($"{missing.Count} dossier(s) relié(s) sur vos autres postes ne le sont pas sur celui-ci : menu de l'icône, « Retrouver mes dossiers et réglages… ».",
                      $"{missing.Count} folder(s) linked on your other PCs are not linked on this one: icon menu, \"Recover my folders and settings…\"."), ToolTipIcon.Info, RecoverFolders);
            }, null);
        });
    }

    /// <summary>« Retrouver mes dossiers et réglages… » : relie les dossiers choisis et reprend les préférences.</summary>
    internal void RecoverFolders() => RecoverFolders(null);

    private void RecoverFolders(List<Core.Settings.PcSettings>? pcs)
    {
        if (_recovering) return;
        _recovering = true;
        try
        {
            pcs ??= WorkProgressForm.Run(null, T("Recherche de vos autres postes", "Looking for your other PCs"), null, _ => RoamingSettings.ReadAll(_config, _log), quick: true);
            using var dlg = new RoamingDialog(_config, pcs);
            if (dlg.ShowDialog() != DialogResult.OK) return;
            bool restart = dlg.Preferences is { } prefs && RoamingSettings.ApplyPreferences(_config, prefs.Preferences, _log);
            foreach (var link in dlg.Links) AddLink(link, open: false);
            SaveConfig();
            if (dlg.Preferences is not null) { RefreshFolderIcons(); RefreshShareRedirect(); }
            _log($"Retrouvés depuis les autres postes : {dlg.Links.Count} dossier(s){(dlg.Preferences is null ? "" : ", préférences")}{(dlg.Failed.Count > 0 ? $", {dlg.Failed.Count} échec(s)" : "")}.");
            var text = T($"{dlg.Links.Count} dossier(s) relié(s) sur ce poste.", $"{dlg.Links.Count} folder(s) linked on this PC.")
                + (dlg.Preferences is null ? "" : T(" Préférences reprises.", " Preferences applied."))
                + (dlg.Failed.Count == 0 ? "" : T("\n\nNon reliés :\n", "\n\nNot linked:\n") + string.Join("\n", dlg.Failed))
                + (restart ? T("\n\nAlgosafe redémarre pour changer de langue.", "\n\nAlgosafe restarts to change language.") : "");
            MessageBox.Show(text, "Algosafe", MessageBoxButtons.OK, dlg.Failed.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            if (restart)
            {
                UpdateService.Restart();
                Dispose();
                Application.Exit();
                return;
            }
            Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            _log("Retrouver mes dossiers : " + ex);
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _recovering = false; }
    }
}
