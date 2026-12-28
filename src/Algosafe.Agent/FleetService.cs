using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Réglages du parc (rôle installateur) vus de l'agent : lus sur le partage seulement s'ils sont épinglés sur ce poste,
/// ramenés aux réglages de cette personne (exceptions comprises), gardés dans %LOCALAPPDATA%\Algosafe\parc.json pour
/// rester appliqués sans partage, puis appliqués aux dossiers reliés.
/// </summary>
internal static class FleetService
{
    public static string PathFor(AgentConfig c, string share) => c.Fleet ?? Path.Combine(ShareLayout.Parent(share), FleetDirectory.DefaultName);

    /// <summary>Emplacement des réglages du parc : réglage explicite, sinon à côté du premier dossier relié.</summary>
    public static string? PathFor(AgentConfig c)
    {
        if (c.Fleet is not null) return c.Fleet;
        var beside = c.Folders.FirstOrDefault()?.SharePath is { } share ? PathFor(c, share) : null;
        // 0.20.0 : les derniers réglages suivis, s'il n'y en a pas à côté du premier dossier (ou plus aucun dossier relié).
        try { if (beside is not null && FleetDirectory.Exists(beside)) return beside; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return c.LastFleet ?? beside;
    }

    /// <summary>
    /// Réglages épinglés (null : aucun, ou pas épinglés sur ce poste), en suivant les rattachements signés : un parc
    /// rattaché à un autre mène à cet autre parc, épinglé au passage.
    /// </summary>
    public static FleetDirectory? Load(AgentConfig c, Action<string>? log = null) =>
        PathFor(c) is { } p ? FleetDirectory.LoadPinned(p, PinStore.Default())?.FollowMerges(PinStore.Default(), log) : null;

    /// <summary>Parcs repérés lors du dernier passage, autres que celui suivi (pour prévenir l'installateur).</summary>
    public static IReadOnlyList<SeenFleet> OtherFleets { get; private set; } = [];

    /// <summary>Dossiers parents des partages utilisés (où sont annuaire, parc et fiches de présence).</summary>
    public static IEnumerable<string> Parents(AgentConfig c, FleetDirectory? fleet) =>
        c.Folders.Select(f => ShareLayout.Parent(f.SharePath))
            .Concat(fleet is null ? [] : [Path.GetDirectoryName(Path.GetFullPath(fleet.Path).TrimEnd('\\', '/'))!])
            .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Dépose la fiche de présence de ce poste sur chaque partage utilisé et note les parcs repérés autres que celui suivi.
    /// Un partage injoignable est simplement sauté.
    /// </summary>
    public static void PublishPresence(AgentConfig c, FleetDirectory? followed, Action<string> log)
    {
        var parents = Parents(c, followed).ToList();
        var seen = new List<SeenFleet>();
        foreach (var parent in parents)
        {
            try { if (Presence.Look(parent) is { } f && !seen.Any(x => x.Fingerprint == f.Fingerprint)) seen.Add(f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { }
        }
        var others = seen.Where(f => f.Fingerprint != followed?.Fingerprint && f.MergedInto != followed?.Fingerprint).ToList();
        foreach (var f in others.Where(f => !OtherFleets.Any(o => o.Fingerprint == f.Fingerprint)))
            log($"[Parc] Autre parc repéré : {f.Path} (empreinte {f.Fingerprint[..16]}…).");
        OtherFleets = others;
        var record = new PresenceRecord(1, Presence.IdFor(CurrentSid(c), Environment.MachineName), Program.Version, followed?.Fingerprint, seen, DateTimeOffset.UtcNow);
        foreach (var parent in parents)
        {
            try { Presence.Publish(parent, record); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            // Annuaire, liste des services, parc et fiches de présence : cachés dans l'Explorateur (rien de secret, mais inutiles à voir).
            if (Algosafe.Core.Files.TechnicalFolders.Hide(parent) is > 0 and var n) log($"[Partage] {n} dossier(s) technique(s) masqué(s) dans {parent}.");
        }
    }

    /// <summary>Synthèse des fiches de présence de tous les partages utilisés, pour « Gérer le parc… ».</summary>
    public static FleetSurvey Survey(AgentConfig c, FleetDirectory fleet)
    {
        var records = new List<PresenceRecord>();
        foreach (var parent in Parents(c, fleet))
        {
            try { records.AddRange(Presence.List(parent, DateTimeOffset.UtcNow)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return FleetSurvey.Of(fleet.Fingerprint, records);
    }

    /// <summary>Postes du parc dont l'agent est antérieur à <paramref name="min"/> (version illisible comptée comme ancienne).</summary>
    public static int OlderThan(FleetSurvey survey, Version min) =>
        survey.Versions.Where(v => !Version.TryParse(v.Key, out var ver) || ver < min).Sum(v => int.TryParse(v.Value, out var n) ? n : 0);

    /// <summary>
    /// Annuaire à côté du premier dossier (identité de la personne, installateurs à ajouter). Sans dossier relié : l'annuaire
    /// retenu (0.20.0), sinon celui du parc suivi (0.52.0), pour qu'un poste qui vient d'être installé s'y inscrive.
    /// </summary>
    public static IdentityStore? Identities(AgentConfig c) =>
        c.Folders.FirstOrDefault()?.SharePath is { } share ? ShareLayout.Identities(c, share)
        : (c.Directory ?? c.LastDirectory ?? FleetIdentitiesPath(c.Fleet ?? c.LastFleet)) is { } d ? new IdentityStore(d) : null;

    /// <summary>Annuaire placé à côté des réglages du parc <paramref name="fleetPath"/>.</summary>
    public static string? FleetIdentitiesPath(string? fleetPath) =>
        fleetPath is null ? null : Path.Combine(ShareLayout.Parent(fleetPath), Core.Files.TechnicalFolders.Directory);

    private static string? _lastRegistration; // dernier échec noté, pour ne pas le répéter toutes les heures

    /// <summary>
    /// Inscrit la personne dans l'annuaire du parc suivi quand ses dossiers utilisent un autre annuaire (0.52.2) : même clé,
    /// jamais une nouvelle. L'installateur la voit ainsi dans « Identités » où que soient ses dossiers. Rien n'est fait tant
    /// qu'elle n'a pas de fiche ; un refus (droits, partage injoignable) est réessayé au passage suivant.
    /// </summary>
    public static void RegisterInFleet(AgentConfig c, FleetDirectory? fleet, Action<string> log)
    {
        if (fleet is null || Identities(c) is not { } main) return;
        var target = new IdentityStore(FleetIdentitiesPath(fleet.Path)!);
        try
        {
            if (FleetRules.SamePath(main.Directory, target.Directory)) return;
            if (!PcIdentity.HasOffDomainIdentity && !PcIdentity.IsDomainJoined()) return;
            if (PcIdentity.OwnPublic is { } offDomain)
            {
                if (target.Find(offDomain.Sid) is not null) return;
                target.PublishOffDomain(offDomain);
            }
            else
            {
                var protector = PcIdentity.For(main);
                if (main.Find(protector.CurrentUserSid) is not { } own) return;
                // La clé de l'annuaire habituel est ouverte (et comparée à celle que ce poste a mémorisée) avant d'être recopiée.
                if (target.Find(own.Sid) is null) { using var mine = main.OpenOwn(protector); }
                if (!target.PublishCopy(own)) return;
            }
            _lastRegistration = null;
            log($"[Parc] Identité inscrite aussi dans l'annuaire du parc ({target.Directory}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException
                                       or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            if (_lastRegistration == ex.Message) return;
            _lastRegistration = ex.Message;
            log("[Parc] Identité pas encore inscrite dans l'annuaire du parc : " + ex.Message);
        }
    }

    /// <summary>
    /// Annuaire et parc déplacés (0.54.0) : les chemins de ce poste passent au nouvel emplacement indiqué par le renvoi signé
    /// (annuaire et liste des services de chaque dossier relié, réglages du parc, mises à jour). Vérifié à chaque passage : un
    /// dossier relié plus tard près de l'ancien emplacement suit aussi. Renvoie vrai si un chemin a changé (à enregistrer).
    /// </summary>
    public static bool FollowMove(AgentConfig c, Action<string> log, PinStore? pinStore = null)
    {
        var pins = pinStore ?? PinStore.Default();
        var known = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string? To(string? path)
        {
            if (path is null) return null;
            if (!known.TryGetValue(path, out var to)) known[path] = to = FleetMove.Resolve(path, pins, m => log("[Parc] " + m));
            return to;
        }
        string? ServicesTo(string? path) => To(path) is { } to && Core.Services.ServiceDirectory.IsPinned(to, pins) ? to : null;

        // Emplacements réellement utilisés, calculés avant tout changement : les uns servent à trouver les autres.
        var links = c.Folders.Select(f => (Link: f, Directory: To(ShareLayout.IdentitiesPath(c, f.SharePath)), Services: ServicesTo(ShareLayout.ServicesPath(c, f.SharePath)))).ToList();
        string? directory = To(c.Directory), lastDirectory = To(c.LastDirectory), services = ServicesTo(c.Services), lastServices = ServicesTo(c.LastServices);
        string? updates = To(UpdateService.DirFor(c)), fleet = To(PathFor(c));
        if (known.Values.All(v => v is null)) return false;

        // Sa fiche d'abord : tant qu'elle n'est pas utilisable au nouvel endroit, ce poste garde l'ancien.
        foreach (var (from, to) in known.Where(k => k.Value is not null && Path.GetFileName(k.Key) == Core.Files.TechnicalFolders.Directory))
            if (!MoveOwnRecord(from, to!, log)) return false;

        foreach (var (link, d, s) in links)
        {
            if (d is not null) link.Directory = d;
            if (s is not null) link.Services = s;
        }
        c.Directory = directory ?? c.Directory;
        c.LastDirectory = lastDirectory ?? c.LastDirectory;
        c.Services = services ?? c.Services;
        c.LastServices = lastServices ?? c.LastServices;
        c.Updates = updates ?? c.Updates;
        if (fleet is not null)
        {
            c.FleetMovedFrom = ShareLayout.Parent(PathFor(c)!);
            c.Fleet = c.LastFleet = fleet;
        }
        foreach (var (from, to) in known.Where(k => k.Value is not null)) log($"[Parc] Déplacé par un installateur : {from} → {to}");
        return true;
    }

    /// <summary>
    /// Vérifie que la fiche de cette personne est utilisable dans l'annuaire déplacé (la même clé), et la reprend à son nom :
    /// l'installateur l'a copiée, elle appartient donc à son compte. Personne sans fiche : rien à faire.
    /// </summary>
    private static bool MoveOwnRecord(string from, string to, Action<string> log)
    {
        try
        {
            if (!PcIdentity.HasOffDomainIdentity && !PcIdentity.IsDomainJoined()) return true;
            var target = new IdentityStore(to);
            if (PcIdentity.OwnPublic is { } offDomain)
            {
                if (target.Find(offDomain.Sid) is null) target.PublishOffDomain(offDomain);
                return true;
            }
            var source = new IdentityStore(from);
            var protector = PcIdentity.For(source);
            if (source.Find(protector.CurrentUserSid) is not { } own) return true;
            using (source.OpenOwn(protector)) { } // comparée à la clé mémorisée par ce poste, et mémorisée s'il ne la connaissait pas
            target.PublishCopy(own);
            try { target.TakeBackOwn(protector); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log("[Parc] Fiche pas encore reprise dans le nouvel annuaire : " + ex.Message); }
            using (target.OpenOwn(protector)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException
                                       or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            log($"[Parc] Annuaire déplacé vers {to}, pas encore suivi : {ex.Message}");
            return false;
        }
    }

    /// <summary>Postes du parc vus à l'ancien emplacement et pas encore au nouveau (null : pas de déplacement suivi, ou ancien dossier supprimé).</summary>
    public static int? NotMovedYet(AgentConfig c, FleetDirectory fleet)
    {
        if (c.FleetMovedFrom is not { } old || !FleetMove.HasNotice(old)) return null;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var here = Presence.List(ShareLayout.Parent(fleet.Path), now).Select(r => r.Id).ToHashSet();
            return Presence.List(old, now).Count(r => r.FleetFingerprint == fleet.Fingerprint && !here.Contains(r.Id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Identifiant de la personne : identité sans domaine de ce poste, sinon compte Windows.</summary>
    public static string CurrentSid(AgentConfig c) =>
        Identities(c) is { } store ? PcIdentity.For(store).CurrentUserSid
        : System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "";

    /// <summary>
    /// Relit les réglages du parc et met à jour le cache. Partage injoignable : le cache reste tel quel.
    /// Renvoie les réglages de cette personne (ceux du cache si le partage ne répond pas).
    /// </summary>
    public static FleetSettings Refresh(AgentConfig c, Action<string> log)
    {
        var before = FleetCache.Read();
        try
        {
            if (FollowMove(c, log)) c.Save();
            var fleet = Load(c, m => log("[Parc] " + m));
            if (fleet is not null && !string.Equals(c.LastFleet, fleet.Path, StringComparison.OrdinalIgnoreCase))
            {
                c.LastFleet = fleet.Path; // retenu pour le retrouver sans dossier relié (0.20.0)
                c.Save();
            }
            if (fleet is not null && PathFor(c) is { } usual && !FleetRules.SamePath(usual, fleet.Path))
            {
                log($"[Parc] Ce poste suit maintenant le parc de {fleet.Path} (rattachement ou déplacement signé par un installateur).");
                if (FleetMove.HasNotice(ShareLayout.Parent(usual))) c.FleetMovedFrom = ShareLayout.Parent(usual);
                c.Fleet = fleet.Path;
                c.Save();
            }
            PublishPresence(c, fleet, log);
            RegisterInFleet(c, fleet, log);
            LicenceService.Check(c, fleet, log);
            People.SetShared("parc", fleet?.Current.SharedAccounts() ?? []);
            var sid = CurrentSid(c);
            // Réglages des responsables de service (0.17.0) d'abord, puis ceux de l'installateur, qui ont le dernier mot.
            var now = fleet is null ? FleetRules.WithoutFleet(ServiceSettings(c, sid, log), c.PostQuantumOff)
                : ServiceSettings(c, sid, log).With(fleet.Current.For(sid));
            if (now != before)
            {
                FleetCache.Write(now);
                PcIdentity.Forget();
                log($"[Parc] Réglages imposés : {now.Describe()}" + (fleet is null ? "" : $" (version {fleet.Current.Sequence})."));
            }
            return now;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return before; // hors ligne : on garde les derniers réglages connus
        }
        catch (InvalidDataException ex)
        {
            log("[Parc] Réglages du parc refusés : " + ex.Message);
            return before;
        }
    }

    /// <summary>
    /// Réglages imposés à cette personne par les responsables de ses services, dans les listes des services déjà épinglées
    /// sur ce poste (aucune question posée ici). Liste injoignable ou refusée : ignorée.
    /// </summary>
    public static FleetSettings ServiceSettings(AgentConfig c, string sid, Action<string> log)
    {
        var result = FleetSettings.None;
        foreach (var path in c.Folders.Select(f => ShareLayout.ServicesPath(c, f.SharePath)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Core.Services.ServiceDirectory.Exists(path) || !Core.Services.ServiceDirectory.IsPinned(path, PinStore.Default())) continue;
                result = FleetSettings.Strictest(result, Core.Services.ServiceDirectory.LoadPinned(path, PinStore.Default()).Current.SettingsFor(sid));
            }
            catch (InvalidDataException ex) { log("[Services] Liste des services refusée : " + ex.Message); }
        }
        return result;
    }

    /// <summary>
    /// Épingle les réglages du parc avec l'empreinte donnée par l'installateur (installation ou « Réglages… »). Partage
    /// injoignable (poste hors réseau, droits pas encore donnés) : l'empreinte complète du programme d'installation est
    /// épinglée sans lecture et les réglages seront vérifiés puis appliqués dès qu'ils seront joignables (0.41.0) ; null alors.
    /// </summary>
    public static FleetDirectory? Pin(AgentConfig c, string? path, string fingerprint, Action<string> say)
    {
        path ??= PathFor(c) ?? throw new ArgumentException(T("Indiquez l'emplacement des réglages du parc (dossier .algosafe-parc du partage).", "Give the location of the fleet settings (the share's .algosafe-parc folder)."));
        var d = FleetDirectory.PinAtInstall(path, PinStore.Default(), fingerprint);
        if (PathFor(c) is not { } usual || !string.Equals(Path.GetFullPath(usual), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
        {
            c.Fleet = path;
            c.Save();
        }
        if (d is null)
        {
            say(T($"Réglages du parc injoignables pour l'instant ({path}) : leur empreinte est épinglée, ils seront vérifiés et appliqués dès que ce poste atteindra le partage.",
                  $"Fleet settings unreachable for now ({path}): their fingerprint is pinned, they will be checked and applied as soon as this PC reaches the share."));
            Program.Log($"[Parc] Empreinte épinglée sans lecture (partage injoignable) : {path}, {InstallPin.Normalize(fingerprint)[..16]}….");
        }
        else say(T($"Réglages du parc épinglés : {path} (version {d.Current.Sequence}, {d.Current.Installers.Count} installateur(s)).", $"Fleet settings pinned: {path} (version {d.Current.Sequence}, {d.Current.Installers.Count} installer(s))."));
        return d;
    }

    /// <summary>Applique les réglages imposés aux dossiers reliés ; vrai si quelque chose a changé.</summary>
    public static bool Apply(AgentConfig c, FleetSettings s)
    {
        bool changed = false;
        foreach (var link in c.Folders)
        {
            if (s.OfflineAllowed == false && link.Offline) { link.Offline = false; changed = true; }
            if (s.Paranoid is { } p && link.Paranoid != p) { link.Paranoid = p; changed = true; }
            if (s.MaxOfflineDays is { } max)
            {
                var days = link.OfflineDays ?? 7;
                if (days == 0 || days > max) { link.OfflineDays = max == 7 ? null : max; changed = true; }
            }
        }
        return changed;
    }
}
