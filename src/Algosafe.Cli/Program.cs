using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Backup;
using Algosafe.Core.Files;
using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using Algosafe.Core.Sync;
using Algosafe.Core.Updates;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Cli;

/// <summary>
/// Outil en ligne de commande du prototype. Il manipule directement un dossier (local ou sur le partage)
/// pour valider le format et les règles d'accès avant d'écrire l'agent avec l'API Cloud Files.
/// </summary>
public static partial class Program
{
    public static int Main(string[] args)
    {
        // Fiche d'identité du compte mémorisée sur le poste (fiche fabriquée ou remplacée dans l'annuaire refusée).
        // Pas en simulation : les essais y créent plusieurs identités factices pour le même compte.
        if (!args.Contains("--simulation")) IdentityStore.Guard = new OwnIdentityGuard(PinStore.Default());
        try
        {
            var a = new Args(args);
            var sent = RecoveryNotices.FlushQueue();
            if (sent > 0) Console.WriteLine(T($"{sent} avis de récupération en attente envoyé(s) aux administrateurs.", $"{sent} pending recovery notice(s) sent to the administrators."));
            switch (a.Positional(0), a.Positional(1))
            {
                case ("identite", "creer"): return CreateIdentity(a);
                case ("identite", "afficher"): return ShowIdentity(a);
                case ("identite", "post-quantique") when a.Positional(2) == "creer": return CreateDomainPostQuantum(a);
                case ("identite", "post-quantique") when a.Positional(2) == "restaurer": return RestoreDomainPostQuantum(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "creer": return CreateOffDomainIdentity(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "restaurer": return RestoreOffDomainIdentity(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "protection": return ChangeOffDomainProtection(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "publier": return PublishOffDomainIdentity(a);
                case ("recuperation", "creer"): return CreateRecovery(a);
                case ("recuperation", "post-quantique"): return UpgradeRecovery(a);
                case ("recuperation", "cle-de-securite"): return RecoverySecurityKeyCommand(a);
                case ("dossier", "creer"): return CreateFolder(a);
                case ("dossier", "afficher"): return ShowFolder(a);
                case ("dossier", "ajouter"): return AddMember(a);
                case ("dossier", "inviter"): return Invite(a);
                case ("dossier", "accepter-reponse"): return AcceptAnswer(a);
                case ("invitation", "ouvrir"): return OpenInvitation(a);
                case ("licence", "verifier"): return CheckLicence(a);
                case ("licence", "installer"): return InstallLicence(a);
                case ("licence", "etat"): return LicenceState(a);
                case ("licence", "demander"): return RequestLicence(a);
                case ("dossier", "retirer"): return RemoveMember(a);
                case ("dossier", "fin-acces"): return SetExpiry(a);
                case ("dossier", "transmettre"): return Transfer(a);
                case ("dossier", "renommer"): return RenameFolder(a);
                case ("dossier", "renommer-deplacer"): return SetMoveControl(a);
                case ("dossier", "avis"): return ShowNotices(a);
                case ("dossier", "service"): return ApplyServices(a);
                case ("dossier", "en-clair"): return PlainFiles(a);
                case ("dossier", "rechiffrer"): return Reencrypt(a);
                case ("dossier", "post-quantique"): return UpgradeFolderPostQuantum(a);
                case ("dossier", "activite"): return ShowActivity(a);
                case ("dossier", "verifier"): return VerifyFolder(a);
                case ("corbeille", "lister" or "restaurer" or "vider"): return Trash(a);
                case ("versions", "lister" or "restaurer"): return Versions(a);
                case ("dossier", "code-personnel"): return NewPersonalCode(a);
                case ("services", "creer"): return CreateServices(a);
                case ("services", "afficher"): return ShowServices(a);
                case ("services", "ajouter"): return EditServices(a, (l, me) => ServiceRules.AddService(l, a.Require("nom"), a.Require("cadre"),
                    VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation")), a.Option("pole")));
                case ("services", "pole-ajouter"): return EditServices(a, (l, me) => ServiceRules.AddPole(l, a.Require("nom"), a.Require("cadre"),
                    VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
                case ("services", "pole-responsable"): return EditServices(a, (l, me) => ServiceRules.ChangePoleManager(l, a.Require("nom"), a.Require("cadre"),
                    VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
                case ("services", "pole-retirer"): return EditServices(a, (l, me) => ServiceRules.RemovePole(l, a.Require("nom")));
                case ("services", "rattacher"): return EditServices(a, (l, me) => ServiceRules.SetServicePole(l, a.Require("nom"), a.Option("pole")));
                case ("services", "cadre"): return EditServices(a, (l, me) => ServiceRules.ChangeCadre(l, a.Require("nom"), a.Require("cadre"),
                    VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
                case ("services", "membre"): return EditServices(a, (l, me) => ServiceRules.SetMember(l, a.Require("nom"), a.Require("sid"),
                    a.Option("retirer") is not ("oui" or "1"), shared: a.Option("partage") is "oui" or "1"));
                case ("services", "type"): return EditServices(a, (l, me) => ServiceRules.SetShared(l, a.Require("nom"), a.Require("sid"),
                    a.Require("partage") switch { "oui" or "1" => true, "non" or "0" => false, var v => throw new ArgumentException(T($"--partage : oui ou non, pas « {v} ».", $"--partage: oui or non, not \"{v}\".")) }));
                case ("services", "reglages"):
                {
                    var service = a.Require("nom");
                    var sid = a.Require("sid");
                    return EditServices(a, (l, me) => ServiceRules.SetMemberSettings(l, service, sid,
                        FleetOptions(a, l.Service(service)?.SettingsOf(sid) ?? FleetSettings.None)));
                }
                case ("services", "dernier-recours"): return EditServices(a, (l, me) => ServiceRules.SetLastResort(l, ReadPublic(a.Require("recuperation"))));
                case ("services", "domaine"): return EditServices(a, (l, me) => ServiceRules.SetDomainOnly(l,
                    a.Require("domaine") is "non" or "no" ? null : a.Require("domaine")));
                case ("services", "pole"): return ChangePole(a);
                case ("parc", "creer"): return CreateFleet(a);
                case ("parc", "afficher"): return ShowFleet(a);
                case ("parc", "epingler"):
                {
                    var d = FleetDirectory.PinExplicit(FleetPath(a), PinStore.Default(), a.Require("empreinte"));
                    Console.WriteLine(T($"Réglages du parc épinglés sur ce poste ({d.Path}, version {d.Current.Sequence}). L'agent les applique dans l'heure.", $"Fleet settings pinned on this PC ({d.Path}, version {d.Current.Sequence}). The agent applies them within the hour."));
                    return 0;
                }
                case ("parc", "regler"): return EditFleet(a, (r, k, me) => FleetRules.SetSettings(r, FleetOptions(a, r.Settings), k, me));
                case ("parc", "exception"):
                {
                    var name = a.RequirePositional(2, T("nom de l'exception", "exception name"));
                    var existing = LoadFleet(a).Current.Exceptions.FirstOrDefault(e => string.Equals(e.Label, name, StringComparison.OrdinalIgnoreCase));
                    if (a.Option("retirer") is "oui" or "1")
                        return EditFleet(a, (r, k, me) => FleetRules.SetException(r, name, [], FleetSettings.None, k, me));
                    var sids = a.Option("personnes") is { } list ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
                        : existing?.Sids.ToList() ?? throw new ArgumentException(T("Option manquante : --personnes.", "Missing option: --personnes."));
                    return EditFleet(a, (r, k, me) => FleetRules.SetException(r, name, sids, FleetOptions(a, existing?.Settings ?? FleetSettings.None), k, me));
                }
                case ("parc", "personne"):
                {
                    var sid = a.Require("sid");
                    var current = LoadFleet(a).Current.Person(sid)?.Settings ?? FleetSettings.None;
                    var settings = a.Option("retirer") is "oui" or "1" ? FleetSettings.None : FleetOptions(a, current);
                    return EditFleet(a, (r, k, me) => FleetRules.SetPerson(r, sid, sid, settings, k, me));
                }
                case ("parc", "installateur") when a.Positional(2) == "ajouter":
                    return EditFleet(a, (r, k, me) => FleetRules.AddInstaller(r,
                        FleetRules.InstallerFromStore(FleetIdentities(a), a.Require("sid"), a.Require("sid"), a.Require("empreinte")), k, me));
                case ("parc", "postes"): return FleetPosts(a);
                case ("parc", "licence"):
                    return EditFleet(a, (r, k, me) => FleetRules.SetRequiredLicence(r, a.Option("titulaire") is { } t ? t
                        : a.Flag("aucune") ? null : throw new ArgumentException(T("Option manquante : --titulaire <nom> ou --aucune.", "Missing option: --titulaire <name> or --aucune.")), k, me));
                case ("parc", "rattacher"):
                {
                    var target = FleetDirectory.Load(a.Require("vers"));
                    var current = LoadFleet(a);
                    return EditFleet(a, (r, k, me) => FleetRules.MergeInto(current, target, a.Require("empreinte"), k, me));
                }
                case ("parc", "reprendre"):
                {
                    var merged = FleetDirectory.Load(a.Require("depuis"));
                    var mine = LoadFleet(a);
                    if (merged.Current.MergedInto?.Fingerprint != mine.Fingerprint)
                        throw new InvalidOperationException(T("Ce parc n'est pas rattaché au vôtre : seul un parc rattaché par un de ses installateurs peut être repris.", "This fleet is not attached to yours: only a fleet attached by one of its installers can be taken over."));
                    foreach (var i in merged.Current.Installers.Where(i => mine.Current.Installer(i.Sid) is null))
                        EditFleet(a, (r, k, me) => FleetRules.AddInstaller(r, i, k, me));
                    return merged.Current.Exceptions.Count == 0 ? 0 : EditFleet(a, (r, k, me) => FleetRules.ImportExceptions(r, merged.Current, k, me));
                }
                case ("parc", "installateur") when a.Positional(2) == "retirer":
                    return EditFleet(a, (r, k, me) => FleetRules.RemoveInstaller(r, a.Require("sid"), k, me));
                case ("services", "epingler"):
                {
                    var path = ServicesPath(a);
                    var d = ServiceDirectory.PinExplicit(path, PinStore.Default(), a.Require("empreinte"));
                    Console.WriteLine(T($"Liste des services épinglée sur ce poste ({path}, version {d.Current.Sequence}).", $"Department list pinned on this PC ({path}, version {d.Current.Sequence})."));
                    return 0;
                }
                case ("sauvegarde", "faire"): return BackupFolders(a);
                case ("sauvegarde", "lister"): return ListBackups(a);
                case ("sauvegarde", "restaurer"): return RestoreBackups(a);
                case ("chiffrer", _): return EncryptFiles(a);
                case ("lister", _): return ListFiles(a);
                case ("dechiffrer", _): return DecryptFile(a);
                default: Console.WriteLine(English ? UsageEnglish : Usage); return a.Positional(0) is null ? 0 : 2;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or ArgumentException or IOException or System.Security.Cryptography.CryptographicException)
        {
            Console.Error.WriteLine(T("Erreur : ", "Error: ") + ex.Message);
            return 1;
        }
    }

    /// <summary>Lecture sans écho ; ALGOSAFE_PHRASE permet l'automatisation sur le poste de l'éditeur.</summary>
    private static string Passphrase(string prompt)
    {
        if (Environment.GetEnvironmentVariable("ALGOSAFE_PHRASE") is { } env) return env;
        Console.Write(prompt);
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var sb = new System.Text.StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
            if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        }
        Console.WriteLine();
        return sb.ToString();
    }

    // ---------- Utilitaires ----------

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Protecteur des enveloppes. <paramref name="folder"/> (ou --annuaire) donne l'annuaire où lire la clé publique
    /// des membres sans domaine.
    /// </summary>
    private static IMemberKeyProtector Protector(Args a, string? folder = null, IdentityStore? explicitStore = null)
    {
        var store = explicitStore ?? (folder is not null ? Identities(a, folder) : a.Option("annuaire") is { } d ? new IdentityStore(d) : null);
        var sim = a.Option("simulation");
        if (sim is not null)
        {
            Console.Error.WriteLine(T("ATTENTION : DPAPI-NG simulé, les clés sont stockées en clair. Tests uniquement.", "WARNING: simulated DPAPI-NG, keys are stored unencrypted. Tests only."));
            return new IdentityProtector(new InsecureSimulationProtector(sim), store, null);
        }
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException(T("DPAPI-NG n'existe que sous Windows. Ailleurs, utilisez --simulation <SID> pour tester.", "DPAPI-NG only exists on Windows. Elsewhere, use --simulation <SID> to test."));
        if (PcIdentity.Own() is { } own)
            return store is not null ? PcIdentity.For(store) : new IdentityProtector(null, null, own);
        if (!PcIdentity.IsDomainJoined() && !PcIdentity.OffDomainAllowed)
            throw new InvalidOperationException(T("Ce poste n'est pas dans un domaine et le mode sans domaine y est désactivé (réglages de l'agent ou stratégie de l'organisation).", "This PC is not in a domain and no-domain mode is turned off on it (agent settings or organization policy)."));
        if (!PcIdentity.IsDomainJoined())
            throw new InvalidOperationException(T("Ce poste n'est pas dans un domaine : créez d'abord votre identité avec « algosafe identite sans-domaine creer --nom <nom> » " +
                                                "(ou retrouvez-la avec « identite sans-domaine restaurer »).",
                                                "This PC is not in a domain: first create your identity with \"algosafe identite sans-domaine creer --nom <name>\" " +
                                                "(or recover it with \"identite sans-domaine restaurer\")."));
        var domain = DpapiNgProtector.Create();
        return new IdentityProtector(domain, store, null) { DomainPostQuantumKey = PcIdentity.DomainPostQuantumKey(domain.CurrentUserSid) };
    }

    private static IdentityStore Identities(Args a, string folder)
    {
        if (a.Option("annuaire") is { } explicitPath) return new(explicitPath);
        var services = a.Option("services") ?? FolderServicesPath(folder);
        return new(ShareLocator.Directory(folder, ServiceDirectory.Exists(services) ? services : null, [])
                   ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder))!, TechnicalFolders.Directory));
    }

    /// <summary>
    /// Liste des services d'un dossier : à côté de lui (comme avant la 0.19.3), sinon la plus proche des dossiers parents
    /// déjà épinglée sur ce poste (une liste trouvée plus haut n'est jamais épinglée sans son empreinte).
    /// </summary>
    private static string FolderServicesPath(string folder)
    {
        var beside = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder))!, ServiceDirectory.DefaultName);
        if (ServiceDirectory.Exists(beside)) return beside;
        return ShareLocator.Up(folder, ServiceDirectory.DefaultName, p => ServiceDirectory.Exists(p) && ServiceDirectory.IsPinned(p, PinStore.Default())).FirstOrDefault() ?? beside;
    }

    private static FolderJournal LoadJournal(string folder)
    {
        // La liste des services, si elle est à côté du dossier, sert à vérifier les changements de clés de récupération.
        var servicesPath = FolderServicesPath(folder);
        var services = ServiceDirectory.Exists(servicesPath) ? ServiceDirectory.LoadPinned(servicesPath, PinStore.Default()) : null;
        return SecureFolder.LoadJournal(folder, PinStore.Default(), services is null ? null : services.At);
    }

    private static Role ParseRole(string s) => s.ToLowerInvariant() switch
    {
        "lecteur" => Role.Reader, "redacteur" or "rédacteur" => Role.Writer,
        "coadmin" or "co-administrateur" => Role.CoAdmin,
        _ => throw new ArgumentException(T("Rôle inconnu : lecteur, redacteur ou coadmin.", "Unknown role: lecteur, redacteur or coadmin.")),
    };

    private static string Fingerprint(byte[] publicKey)
    {
        var hex = Convert.ToHexString(Algosafe.Core.Signing.SigningPublicKey.FingerprintOf(publicKey));
        return string.Join(" ", Enumerable.Range(0, 8).Select(i => hex.Substring(i * 4, 4)));
    }

    private static string SafeFileName(string name)
    {
        var clean = new string(Path.GetFileName(name).Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '\\' or '/' or ':' ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(clean) || clean is "." or ".." ? "fichier" : clean;
    }
}
