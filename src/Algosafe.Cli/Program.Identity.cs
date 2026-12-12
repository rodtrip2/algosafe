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

// Commandes « identite » et « recuperation » : identités, clés de récupération, clé de sécurité.
public static partial class Program
{
    // ---------- Identité et récupération ----------

    private static int CreateIdentity(Args a)
    {
        var protector = Protector(a);
        var store = Identities(a, a.Option("annuaire") ?? throw new ArgumentException(T("Précisez --annuaire.", "Specify --annuaire.")));
        var record = store.Create(protector);
        Console.WriteLine(T($"Clé de signature créée pour {record.Sid}.", $"Signing key created for {record.Sid}."));
        Console.WriteLine(T($"Empreinte : {Fingerprint(record.PublicKey)}", $"Fingerprint: {Fingerprint(record.PublicKey)}"));
        Console.WriteLine(T("Faites vérifier cette empreinte de vive voix par les administrateurs qui vous ajoutent.", "Have the administrators who add you check this fingerprint out loud."));
        return 0;
    }

    private static int ShowIdentity(Args a)
    {
        var protector = Protector(a);
        var record = new IdentityStore(a.Require("annuaire")).Find(protector.CurrentUserSid)
            ?? throw new InvalidOperationException(T("Aucune clé de signature pour ce compte dans cet annuaire.", "No signing key for this account in this directory."));
        if (record.Name is not null) Console.WriteLine(T($"Nom : {record.Name}", $"Name: {record.Name}"));
        Console.WriteLine(T($"Compte : {record.Sid}", $"Account: {record.Sid}"));
        Console.WriteLine(T($"Empreinte : {Fingerprint(record.PublicKey)}", $"Fingerprint: {Fingerprint(record.PublicKey)}"));
        return 0;
    }

    /// <summary>Clé post-quantique du compte du domaine (comme l'agent quand le parc l'impose) ; code papier affiché une fois.</summary>
    private static int CreateDomainPostQuantum(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("Commande réservée à Windows.", "Windows-only command."));
        var (store, protector, record) = DomainAccount(a);
        var local = PcIdentity.LoadPostQuantum(record.Sid);
        if (DomainPostQuantum.VerifiedPublicKey(record) is { } published)
        {
            Console.WriteLine(local is not null && local.PublicKey.AsSpan().SequenceEqual(published)
                ? T("Ce compte a déjà sa clé post-quantique sur ce poste.", "This account already has its post-quantum key on this PC.")
                : T("La fiche porte déjà une clé post-quantique : retrouvez-la avec « identite post-quantique restaurer ».", "The record already carries a post-quantum key: recover it with \"identite post-quantique restaurer\"."));
            return local is not null && local.PublicKey.AsSpan().SequenceEqual(published) ? 0 : 1;
        }
        using var signing = store.OpenOwn(protector);
        if (local?.Backup is not null)
        {
            store.PublishPostQuantum(DomainPostQuantum.Attach(record, signing, local));
            Console.WriteLine(T("Clé post-quantique de ce poste publiée dans l'annuaire.", "This PC's post-quantum key published in the directory."));
            return 0;
        }
        var (updated, created, code) = DomainPostQuantum.Create(record, signing, new WindowsAccountKeyProtection());
        PcIdentity.SavePostQuantum(created);
        store.PublishPostQuantum(updated);
        Console.WriteLine(T($"Clé post-quantique créée pour {record.Sid} et publiée.", $"Post-quantum key created for {record.Sid} and published."));
        Console.WriteLine();
        Console.WriteLine(T("  CODE PAPIER : ", "  PAPER CODE: ") + code);
        Console.WriteLine();
        Console.WriteLine(T("Recopiez ce code sur papier : il retrouve cette clé sur un autre poste. Il ne sera plus jamais affiché.", "Write this code down on paper: it recovers this key on another PC. It will never be shown again."));
        return 0;
    }

    private static int RestoreDomainPostQuantum(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("Commande réservée à Windows.", "Windows-only command."));
        var (_, _, record) = DomainAccount(a);
        if (DomainPostQuantum.VerifiedPublicKey(record) is null) throw new InvalidOperationException(T("Cette fiche n'a pas de clé post-quantique.", "This record has no post-quantum key."));
        var code = a.Option("code");
        if (code is null) { Console.Write(T("Code papier post-quantique : ", "Post-quantum paper code: ")); code = Console.ReadLine() ?? ""; }
        PcIdentity.SavePostQuantum(DomainPostQuantum.Restore(record, code, new WindowsAccountKeyProtection()));
        Console.WriteLine(T("Clé post-quantique retrouvée sur ce poste.", "Post-quantum key recovered on this PC."));
        return 0;
    }

    private static (IdentityStore Store, IMemberKeyProtector Protector, IdentityRecord Record) DomainAccount(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("Commande réservée à Windows.", "Windows-only command."));
        if (PcIdentity.Own() is not null) throw new InvalidOperationException(T("Identité sans domaine : elle est hybride dès sa création quand le parc l'impose ; rien à faire ici.", "No-domain identity: it is hybrid from creation when the fleet requires it; nothing to do here."));
        var store = new IdentityStore(a.Require("annuaire"));
        var protector = Protector(a, explicitStore: store);
        var record = store.Find(protector.CurrentUserSid)
            ?? throw new InvalidOperationException(T("Aucune clé de signature pour ce compte dans cet annuaire (algosafe identite creer).", "No signing key for this account in this directory (algosafe identite creer)."));
        return (store, protector, record);
    }

    private static int CreateOffDomainIdentity(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("L'identité sans domaine est protégée par le compte Windows : commande réservée à Windows.", "The no-domain identity is protected by the Windows account: Windows-only command."));
        if (PcIdentity.HasOffDomainIdentity) throw new InvalidOperationException(T("Ce compte a déjà une identité sans domaine sur ce poste : ", "This account already has a no-domain identity on this PC: ") + PcIdentity.DefaultFile);
        var (record, local, code) = OffDomainIdentity.Create(a.Require("nom"), new WindowsAccountKeyProtection());
        Console.WriteLine(T($"Identité créée : {record.Name} ({record.Sid})", $"Identity created: {record.Name} ({record.Sid})"));
        Console.WriteLine(T($"Empreinte : {Fingerprint(record.PublicKey)}", $"Fingerprint: {Fingerprint(record.PublicKey)}"));
        Console.WriteLine();
        Console.WriteLine(T("  CODE PAPIER : ", "  PAPER CODE: ") + code);
        Console.WriteLine();
        Console.WriteLine(T("Recopiez ce code sur papier et gardez-le en lieu sûr : il permet de retrouver votre identité sur un autre poste.", "Write this code down on paper and keep it somewhere safe: it lets you recover your identity on another PC."));
        Console.WriteLine(T("Il ne sera plus jamais affiché.", "It will never be shown again."));
        var file = new PcIdentityFile(local, record);
        PcIdentity.Save(file);
        if (a.Option("annuaire") is { } dir) { new IdentityStore(dir).PublishOffDomain(record); Console.WriteLine(T("Fiche publiée dans ", "Record published in ") + dir); }
        else Console.WriteLine(T("La fiche sera publiée dans l'annuaire du partage à l'ouverture de votre premier dossier.", "The record will be published in the share's directory when you open your first folder."));
        return 0;
    }

    private static int RestoreOffDomainIdentity(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("L'identité sans domaine est protégée par le compte Windows : commande réservée à Windows.", "The no-domain identity is protected by the Windows account: Windows-only command."));
        if (PcIdentity.HasOffDomainIdentity) throw new InvalidOperationException(T("Ce compte a déjà une identité sans domaine sur ce poste : ", "This account already has a no-domain identity on this PC: ") + PcIdentity.DefaultFile);
        var id = a.Require("id");
        var record = new IdentityStore(a.Require("annuaire")).Find(id) ?? throw new InvalidOperationException(T($"Aucune fiche {id} dans cet annuaire.", $"No record {id} in this directory."));
        // Le code est lu au clavier, jamais en argument (il resterait dans l'historique).
        var local = OffDomainIdentity.Restore(record, Passphrase(T($"Code papier de {record.Name} : ", $"Paper code for {record.Name}: ")), new WindowsAccountKeyProtection());
        PcIdentity.Save(new PcIdentityFile(local, record));
        Console.WriteLine(T($"Identité retrouvée sur ce poste : {record.Name} ({record.Sid}).", $"Identity recovered on this PC: {record.Name} ({record.Sid})."));
        return 0;
    }

    private static int PublishOffDomainIdentity(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("Commande réservée à Windows.", "Windows-only command."));
        var file = PcIdentityFile.Load(PcIdentity.DefaultFile) ?? throw new InvalidOperationException(T("Pas d'identité sans domaine sur ce poste.", "No no-domain identity on this PC."));
        new IdentityStore(a.Require("annuaire")).PublishOffDomain(file.Public);
        Console.WriteLine(T($"Fiche de {file.Public.Name} ({file.Public.Sid}) publiée.", $"Record of {file.Public.Name} ({file.Public.Sid}) published."));
        return 0;
    }

    private static int ChangeOffDomainProtection(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("Commande réservée à Windows.", "Windows-only command."));
        ILocalKeyProtection to = a.RequirePositional(3, "protection") switch
        {
            "compte-windows" => new WindowsAccountKeyProtection(),
            "tpm" => TpmKeyProtection.IsAvailable() ? TpmKeyProtection.Best() : throw new InvalidOperationException(T("Aucune puce TPM utilisable sur ce poste.", "No usable TPM chip on this PC.")),
            "cle-de-securite" => SmartCard(a.Option("certificat")),
            var other => throw new ArgumentException(T($"Protection inconnue : {other}.", $"Unknown protection: {other}.")),
        };
        PcIdentity.ChangeProtection(to);
        Console.WriteLine(T($"Clés de votre identité désormais protégées par : {to.Kind}.", $"Your identity keys are now protected by: {to.Kind}."));
        return 0;
    }

    /// <summary>Protection par une clé de sécurité : certificat donné, sinon le seul trouvé (courbe elliptique de préférence).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static ILocalKeyProtection SmartCard(string? thumbprint)
    {
        var all = SmartCardKeyProtection.Candidates();
        if (thumbprint is not null)
        {
            var t = thumbprint.ToUpperInvariant();
            return SmartCardKeyProtection.For(t, all.FirstOrDefault(c => c.Thumbprint == t).Ec);
        }
        var ec = all.Where(c => c.Ec).ToList();
        var pick = (ec.Count > 0 ? ec : all.ToList()) switch
        {
            [var only] => only,
            [] => throw new InvalidOperationException(T("Aucune clé de sécurité trouvée (certificat sur carte à puce, ex. YubiKey PIV 9d en P-256).", "No security key found (certificate on a smart card, e.g. YubiKey PIV 9d in P-256).")),
            var many => throw new ArgumentException(T("Plusieurs certificats : précisez --certificat parmi ", "Several certificates: specify --certificat among ") + string.Join(", ", many.Select(c => $"{c.Thumbprint} ({c.Subject})"))),
        };
        return SmartCardKeyProtection.For(pick.Thumbprint, pick.Ec);
    }

    private static int CreateRecovery(Args a)
    {
        var name = a.Require("nom");
        var dir = a.Require("sortie");
        Directory.CreateDirectory(dir);
        var (pub, priv, code) = RecoveryKeys.Generate(name, hybrid: PostQuantumPolicy.NewKeysHybrid);
        var baseName = Path.Combine(dir, SafeFileName(name));
        File.WriteAllText(baseName + ".pub.json", JsonSerializer.Serialize(pub, JsonOptions));
        File.WriteAllText(baseName + ".prive.json", JsonSerializer.Serialize(priv, JsonOptions));
        Console.WriteLine(T($"Clé de récupération « {name} » créée :", $"Recovery key \"{name}\" created:"));
        Console.WriteLine(T($"  publique : {baseName}.pub.json   (à donner aux créateurs de dossiers)", $"  public:  {baseName}.pub.json   (give it to folder creators)"));
        Console.WriteLine(T($"  privée   : {baseName}.prive.json (inutilisable sans le code)", $"  private: {baseName}.prive.json (useless without the code)"));
        Console.WriteLine();
        Console.WriteLine(T("  CODE PAPIER : ", "  PAPER CODE: ") + code);
        Console.WriteLine();
        Console.WriteLine(T("Recopiez ce code sur papier et remettez-le au détenteur. Il ne sera plus jamais affiché.", "Write this code down on paper and hand it to the holder. It will never be shown again."));
        return 0;
    }

    private static int UpgradeRecovery(Args a)
    {
        var path = a.Require("prive");
        var code = a.Option("code");
        if (code is null)
        {
            Console.Write(T("Code papier de cette clé : ", "Paper code of this key: "));
            code = Console.ReadLine() ?? "";
        }
        var pubPath = RecoveryKeyFiles.Upgrade(path, code);
        var pub = RecoveryKeyFiles.ReadPublic(pubPath);
        Console.WriteLine(T("Clé de récupération passée en post-quantique ; le code papier ne change pas.", "Recovery key upgraded to post-quantum; the paper code does not change."));
        Console.WriteLine(T($"  nouvelle clé publique : {pubPath}", $"  new public key: {pubPath}"));
        Console.WriteLine(T($"  empreinte : {Convert.ToHexString(pub.Fingerprint)}", $"  fingerprint: {Convert.ToHexString(pub.Fingerprint)}"));
        Console.WriteLine();
        Console.WriteLine(T("Ensuite : le responsable des services note cette nouvelle clé dans la liste des services (« algosafe services cadre » ou",
                            "Next: the departments manager records this new key in the department list (\"algosafe services cadre\" or"));
        Console.WriteLine(T("« services pole-responsable », même personne), puis les agents des administrateurs renouvellent la clé des dossiers.",
                            "\"services pole-responsable\", same person), then the administrators' agents renew the folders' key."));
        Console.WriteLine(T("Recopiez aussi le nouveau .prive.json partout où l'ancien était gardé (disques de sauvegarde, copie de secours).",
                            "Also copy the new .prive.json wherever the old one was kept (backup disks, safe copy)."));
        return 0;
    }

    private static IPrfSecurityKey SecurityKeyDevice()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(T("Les clés de sécurité ne sont prises en charge que sous Windows.", "Security keys are only supported on Windows."));
        return new WindowsSecurityKey();
    }

    private static int RecoverySecurityKeyCommand(Args a)
    {
        var action = a.RequirePositional(2, "essai|ajouter|retirer|liste");
        if (action == "essai")
        {
            // Clé de récupération jetable : on vérifie la chaîne complète (création, secret PRF, réouverture) sans rien écrire.
            var device = SecurityKeyDevice();
            Console.WriteLine(T("Branchez votre YubiKey : Windows va demander son code PIN puis de la toucher, deux fois.", "Plug in your YubiKey: Windows will ask for its PIN then for a touch, twice."));
            var (pub, priv, code) = RecoveryKeys.Generate("essai", new Argon2Parameters(1024, 1, 1));
            var withKey = RecoveryKeys.AddSecurityKey(priv, code, device, "essai");
            Console.WriteLine(T("Identifiant créé et secret obtenu. Réouverture : code PIN et toucher encore une fois.", "Credential created and secret obtained. Reopening: PIN and touch once more."));
            using var opened = RecoveryKeys.OpenWithSecurityKey(withKey, device);
            var envelope = RecoveryKeys.Wrap(pub.PublicKey, [42]);
            if (opened.Unwrap(envelope) is not [42]) throw new InvalidOperationException(T("Réouverture incohérente.", "Inconsistent reopening."));
            Console.WriteLine(T($"ESSAI RÉUSSI : cette YubiKey peut servir de clé de récupération (API WebAuthn de Windows {(OperatingSystem.IsWindows() ? WindowsSecurityKey.ApiVersion() : 0)}).",
                                $"TEST PASSED: this YubiKey can be used as a recovery key (Windows WebAuthn API {(OperatingSystem.IsWindows() ? WindowsSecurityKey.ApiVersion() : 0)})."));
            return 0;
        }
        var path = a.Require("prive");
        switch (action)
        {
            case "liste":
            {
                var file = RecoveryKeyFiles.ReadPrivate(path);
                var keys = file.SecurityKeys ?? [];
                Console.WriteLine(T($"Clé de récupération « {file.Label} » : code papier + {keys.Count} clé(s) de sécurité.", $"Recovery key \"{file.Label}\": paper code + {keys.Count} security key(s)."));
                foreach (var k in keys) Console.WriteLine($"  - {k.Label}");
                return 0;
            }
            case "ajouter":
            {
                var name = a.Require("nom");
                var code = a.Option("code");
                if (code is null)
                {
                    Console.Write(T("Code papier de cette clé : ", "Paper code of this key: "));
                    code = Console.ReadLine() ?? "";
                }
                Console.WriteLine(T("Branchez la YubiKey : Windows va demander son code PIN puis de la toucher, deux fois.", "Plug in the YubiKey: Windows will ask for its PIN then for a touch, twice."));
                var file = RecoveryKeyFiles.AddSecurityKey(path, code, SecurityKeyDevice(), name);
                Console.WriteLine(T($"YubiKey « {name} » ajoutée : elle ouvre maintenant cette clé de récupération ({file.SecurityKeys!.Count} clé(s) de sécurité). Le code papier reste valable : gardez-le.",
                                    $"YubiKey \"{name}\" added: it now opens this recovery key ({file.SecurityKeys!.Count} security key(s)). The paper code stays valid: keep it."));
                Console.WriteLine(T("Recopiez ce .prive.json partout où l'ancien était gardé (clé USB, copie de secours).", "Copy this .prive.json wherever the old one was kept (USB drive, safe copy)."));
                return 0;
            }
            case "retirer":
            {
                var name = a.Require("nom");
                var file = RecoveryKeyFiles.RemoveSecurityKey(path, name);
                Console.WriteLine(T($"YubiKey « {name} » retirée ({file.SecurityKeys?.Count ?? 0} restante(s)).", $"YubiKey \"{name}\" removed ({file.SecurityKeys?.Count ?? 0} left)."));
                Console.WriteLine(T("Les anciennes copies du .prive.json l'acceptent encore : remplacez-les aussi.", "Old copies of the .prive.json still accept it: replace them too."));
                return 0;
            }
            default: throw new ArgumentException(T($"Action inconnue : {action}.", $"Unknown action: {action}."));
        }
    }
}
