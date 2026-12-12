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

// Commandes « services » : liste des services et responsables.
public static partial class Program
{
    // ---------- Liste des services ----------

    private static string ServicesPath(Args a, string? folder = null)
    {
        if (a.Option("services") is { } explicitPath) return explicitPath;
        if (folder is not null) return FolderServicesPath(folder);
        if (a.Option("annuaire") is { } dir) return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dir))!, ServiceDirectory.DefaultName);
        throw new ArgumentException(T("Précisez --services <dossier de la liste des services>.", "Specify --services <department list folder>."));
    }

    /// <summary>Liste des services épinglée, ou null si elle n'existe pas à l'emplacement attendu.</summary>
    private static ServiceDirectory? LoadServices(Args a, string? folder = null)
    {
        var path = ServicesPath(a, folder);
        return ServiceDirectory.Exists(path) ? ServiceDirectory.LoadPinned(path, PinStore.Default()) : null;
    }

    private static IdentityStore ServiceIdentities(Args a) =>
        new(a.Option("annuaire") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ServicesPath(a)))!, ".algosafe-annuaire"));

    private static RecoveryPublicKey ReadPublic(string path) =>
        JsonSerializer.Deserialize<RecoveryPublicKey>(File.ReadAllText(path), JsonOptions) ?? throw new InvalidDataException(T("Clé publique illisible : ", "Unreadable public key: ") + path);

    /// <summary>
    /// Clé de signature d'un cadre, lue dans l'annuaire : l'empreinte vérifiée de vive voix (--empreinte, 16 caractères au moins)
    /// doit correspondre, sinon une clé substituée dans l'annuaire passerait inaperçue.
    /// </summary>
    private static byte[] VerifiedKey(Args a, string sid) => ServiceRules.VerifiedKey(ServiceIdentities(a), sid, a.Require("empreinte"));

    private static int CreateServices(Args a)
    {
        var path = ServicesPath(a);
        var protector = Protector(a, path);
        using var key = ServiceIdentities(a).OpenOwn(protector);
        var lastResort = a.Option("dernier-recours") is { } lr ? ReadPublic(lr) : null;
        var directory = ServiceDirectory.Create(path, ServiceRules.Create(key, protector.CurrentUserSid, ReadPublic(a.Require("pole-recuperation")), lastResort));
        PinStore.Default().SetNamed(ServiceDirectory.PinName(path), directory.Versions[0].Hash());
        Console.WriteLine(T($"Liste des services créée dans {path}. Vous êtes responsable des services.", $"Department list created in {path}. You are the departments manager."));
        Console.WriteLine(T($"Empreinte à épingler sur chaque poste : {Convert.ToHexString(directory.Versions[0].Hash())}", $"Fingerprint to pin on each PC: {Convert.ToHexString(directory.Versions[0].Hash())}"));
        return 0;
    }

    private static int ShowServices(Args a)
    {
        var services = LoadServices(a) ?? throw new DirectoryNotFoundException(T("Pas de liste des services à ", "No department list at ") + ServicesPath(a));
        var l = services.Current;
        Console.WriteLine(T($"Liste des services, version {l.Sequence} ({l.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}) : {l.Change}", $"Department list, version {l.Sequence} ({l.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm}): {l.Change}"));
        Console.WriteLine(T($"Responsable des services : {l.PoleSid}  empreinte {Fingerprint(l.PoleSigningKey)}  récupération « {l.PoleRecovery.Label} »", $"Departments manager: {l.PoleSid}  fingerprint {Fingerprint(l.PoleSigningKey)}  recovery \"{l.PoleRecovery.Label}\""));
        Console.WriteLine(l.LastResort is null ? T("Clé de dernier recours : aucune", "Last-resort key: none") : T($"Clé de dernier recours : « {l.LastResort.Label} »", $"Last-resort key: \"{l.LastResort.Label}\""));
        Console.WriteLine(l.DomainOnly is { } rule
            ? T($"Comptes du domaine {rule.DomainSid} seulement (depuis le {rule.Since.LocalDateTime:dd/MM/yyyy}, retrait des autres le {rule.RemovalDate.LocalDateTime:dd/MM/yyyy})", $"Accounts of the {rule.DomainSid} domain only (since {rule.Since.LocalDateTime:yyyy-MM-dd}, others removed on {rule.RemovalDate.LocalDateTime:yyyy-MM-dd})")
            : T("Comptes autorisés : tous", "Allowed accounts: all"));
        foreach (var pole in l.PoleList.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine(T($"Pôle {pole.Name} : responsable {pole.CadreSid}  empreinte {Fingerprint(pole.CadreSigningKey)}  récupération « {pole.CadreRecovery.Label} »", $"Pole {pole.Name}: manager {pole.CadreSid}  fingerprint {Fingerprint(pole.CadreSigningKey)}  recovery \"{pole.CadreRecovery.Label}\""));
        foreach (var s in l.Services.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(s.Pole is null ? T($"Service {s.Name}", $"Department {s.Name}") : T($"Service {s.Name} (pôle {s.Pole})", $"Department {s.Name} (pole {s.Pole})"));
            Console.WriteLine(T($"  responsable de service : {s.CadreSid}  empreinte {Fingerprint(s.CadreSigningKey)}  récupération « {s.CadreRecovery.Label} »", $"  department manager: {s.CadreSid}  fingerprint {Fingerprint(s.CadreSigningKey)}  recovery \"{s.CadreRecovery.Label}\""));
            foreach (var m in s.Members)
            {
                Console.WriteLine(s.IsShared(m) ? T($"  membre : {m} (identifiant partagé)", $"  member: {m} (shared account)") : T($"  membre : {m}", $"  member: {m}"));
                if (s.SettingsOf(m) is { IsEmpty: false } ms) Console.WriteLine(T($"    réglages imposés : {ms.Describe()}", $"    enforced settings: {ms.Describe()}"));
            }
        }
        if (services.Proposal is { } proposal)
            Console.WriteLine(T($"En attente d'une seconde signature : {proposal.Change} (signée par {string.Join(", ", proposal.Signatures.Select(x => x.Sid))})", $"Waiting for a second signature: {proposal.Change} (signed by {string.Join(", ", proposal.Signatures.Select(x => x.Sid))})"));
        return 0;
    }

    private static int EditServices(Args a, Func<ServiceListRecord, string, ServiceListRecord> edit)
    {
        var services = LoadServices(a) ?? throw new DirectoryNotFoundException(T("Pas de liste des services à ", "No department list at ") + ServicesPath(a));
        var protector = Protector(a);
        using var key = ServiceIdentities(a).OpenOwn(protector);
        var next = ServiceRules.Sign(edit(services.Current, protector.CurrentUserSid), protector.CurrentUserSid, key);
        services.Append(next);
        Console.WriteLine(T($"Liste des services, version {next.Sequence} : {next.Change}.", $"Department list, version {next.Sequence}: {next.Change}."));
        Console.WriteLine(T("Les agents des administrateurs de dossiers appliqueront les nouvelles clés de récupération.", "The folder administrators' agents will apply the new recovery keys."));
        return 0;
    }

    /// <summary>Passation par le responsable des services, ou remplacement co-signé par deux responsables de service (clé de pôle perdue).</summary>
    private static int ChangePole(Args a)
    {
        var services = LoadServices(a) ?? throw new DirectoryNotFoundException(T("Pas de liste des services à ", "No department list at ") + ServicesPath(a));
        var protector = Protector(a);
        var me = protector.CurrentUserSid;
        using var key = ServiceIdentities(a).OpenOwn(protector);
        var sid = a.Require("sid");
        var current = services.Current;
        if (me == current.PoleSid)
            return EditServices(a, (l, _) => ServiceRules.ChangePole(l, sid, VerifiedKey(a, sid), ReadPublic(a.Require("recuperation"))));
        if (!current.Services.Any(s => s.CadreSid == me))
            throw new UnauthorizedAccessException(T("Seuls le responsable des services ou deux responsables de service peuvent changer le responsable des services.", "Only the departments manager or two department managers can change the departments manager."));
        var proposal = services.Proposal;
        var draft = ServiceRules.ChangePole(current, sid, VerifiedKey(a, sid), ReadPublic(a.Require("recuperation")));
        if (proposal is not null && proposal.PoleSid == sid && proposal.PoleSigningKey.AsSpan().SequenceEqual(draft.PoleSigningKey)
            && proposal.PoleRecovery.PublicKey.AsSpan().SequenceEqual(draft.PoleRecovery.PublicKey))
        {
            var signed = ServiceRules.Sign(proposal, me, key);
            services.Append(signed);
            Console.WriteLine(T($"Seconde signature apposée : {sid} est le nouveau responsable des services (version {signed.Sequence}).", $"Second signature added: {sid} is the new departments manager (version {signed.Sequence})."));
            return 0;
        }
        services.Propose(ServiceRules.Sign(draft, me, key));
        Console.WriteLine(T("Proposition signée. Un second responsable de service doit lancer la même commande pour la valider.", "Proposal signed. A second department manager must run the same command to confirm it."));
        return 0;
    }

    /// <summary>Applique la liste des services au dossier : nouveau cadre, ou rattachement à un autre service (propriétaire).</summary>
    private static int ApplyServices(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var services = LoadServices(a, folder) ?? throw new DirectoryNotFoundException(T("Pas de liste des services à ", "No department list at ") + ServicesPath(a, folder));
        var protector = Protector(a, folder);
        var journal = SecureFolder.LoadJournal(folder, PinStore.Default(), services.At);
        var service = a.Option("service") ?? journal.Current.Service ?? throw new InvalidOperationException(T("Dossier personnel : il n'est rattaché à aucun service.", "Personal folder: it belongs to no department."));
        var list = services.Current;
        var expected = list.RecoveryFor(service) ?? throw new ArgumentException(T($"Service inconnu : {service}.", $"Unknown department: {service}."));
        service = list.Service(service)!.Name;
        if (service == journal.Current.Service
            && FolderKeys.SameRecovery(expected.Select(r => r.PublicKey), journal.Current.Recovery.Select(r => r.PublicKey)))
        {
            Console.WriteLine(T("Le dossier est déjà à jour avec la liste des services.", "The folder is already up to date with the department list."));
            return 0;
        }
        using var key = Identities(a, folder).OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var (record, newRing) = FolderKeys.Rewrap(journal.Current, ring, expected, service, list.Sequence, protector, key);
        newRing.Dispose();
        journal.Append(record);
        Console.WriteLine(T($"Service {service}, récupération par {string.Join(", ", expected.Select(r => r.Label))} (version de clé {record.KeyVersion}).", $"Department {service}, recovery by {string.Join(", ", expected.Select(r => r.Label))} (key version {record.KeyVersion})."));
        return 0;
    }

    /// <summary>Commandes « algosafe services … ».</summary>
    private static int RunServices(Args a)
    {
        switch (a.Positional(1))
        {
            case "creer": return CreateServices(a);
            case "afficher": return ShowServices(a);
            case "ajouter": return EditServices(a, (l, me) => ServiceRules.AddService(l, a.Require("nom"), a.Require("cadre"),
                VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation")), a.Option("pole")));
            case "pole-ajouter": return EditServices(a, (l, me) => ServiceRules.AddPole(l, a.Require("nom"), a.Require("cadre"),
                VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
            case "pole-responsable": return EditServices(a, (l, me) => ServiceRules.ChangePoleManager(l, a.Require("nom"), a.Require("cadre"),
                VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
            case "pole-retirer": return EditServices(a, (l, me) => ServiceRules.RemovePole(l, a.Require("nom")));
            case "rattacher": return EditServices(a, (l, me) => ServiceRules.SetServicePole(l, a.Require("nom"), a.Option("pole")));
            case "cadre": return EditServices(a, (l, me) => ServiceRules.ChangeCadre(l, a.Require("nom"), a.Require("cadre"),
                VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
            case "membre": return EditServices(a, (l, me) => ServiceRules.SetMember(l, a.Require("nom"), a.Require("sid"),
                a.Option("retirer") is not ("oui" or "1"), shared: a.Option("partage") is "oui" or "1"));
            case "type": return EditServices(a, (l, me) => ServiceRules.SetShared(l, a.Require("nom"), a.Require("sid"),
                a.Require("partage") switch { "oui" or "1" => true, "non" or "0" => false, var v => throw new ArgumentException(T($"--partage : oui ou non, pas « {v} ».", $"--partage: oui or non, not \"{v}\".")) }));
            case "reglages":
            {
                var service = a.Require("nom");
                var sid = a.Require("sid");
                return EditServices(a, (l, me) => ServiceRules.SetMemberSettings(l, service, sid,
                    FleetOptions(a, l.Service(service)?.SettingsOf(sid) ?? FleetSettings.None)));
            }
            case "dernier-recours": return EditServices(a, (l, me) => ServiceRules.SetLastResort(l, ReadPublic(a.Require("recuperation"))));
            case "domaine": return EditServices(a, (l, me) => ServiceRules.SetDomainOnly(l,
                a.Require("domaine") is "non" or "no" ? null : a.Require("domaine")));
            case "pole": return ChangePole(a);
            case "epingler":
            {
                var path = ServicesPath(a);
                var d = ServiceDirectory.PinExplicit(path, PinStore.Default(), a.Require("empreinte"));
                Console.WriteLine(T($"Liste des services épinglée sur ce poste ({path}, version {d.Current.Sequence}).", $"Department list pinned on this PC ({path}, version {d.Current.Sequence})."));
                return 0;
            }
            default: Console.WriteLine(English ? UsageEnglish : Usage); return 2;
        }
    }
}
