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

namespace Algosafe.Cli;

/// <summary>
/// Outil en ligne de commande du prototype. Il manipule directement un dossier (local ou sur le partage)
/// pour valider le format et les règles d'accès avant d'écrire l'agent avec l'API Cloud Files.
/// </summary>
public static class Program
{
    private const string Usage = """
        Algosafe, prototype en ligne de commande

          algosafe identite creer                        Crée votre clé de signature dans l'annuaire
          algosafe identite afficher                     Affiche votre SID et l'empreinte de votre clé
          algosafe identite sans-domaine creer --nom <nom> [--annuaire <dossier>]
                                                         Poste hors domaine : crée votre identité et affiche son code papier
          algosafe identite sans-domaine restaurer --annuaire <dossier> --id <K-...>
                                                         Retrouve votre identité sur un nouveau poste (code papier demandé)
          algosafe identite sans-domaine publier --annuaire <dossier>
                                                         Publie votre fiche dans l'annuaire d'un partage (fait aussi à l'ouverture d'un dossier)
          algosafe identite sans-domaine protection compte-windows|tpm|cle-de-securite [--certificat <empreinte>]
                                                         Change ce qui protège vos clés sur ce poste
          algosafe recuperation creer --nom <nom> --sortie <dossier>
                                                         Crée une clé de récupération et affiche son code papier
          algosafe dossier creer <dossier> [--service <nom>]  Clés de récupération prises dans la liste des services
          algosafe dossier creer <dossier> --recuperation <x.pub.json> [...] [--service <nom>]   (sans liste des services)
          algosafe dossier creer <dossier> --personnel       Dossier personnel : aucun service, code papier personnel
          algosafe dossier code-personnel <dossier>      Nouveau code personnel (l'ancien ne servira plus)
          algosafe dossier service <dossier> [--service <nom>]
                                                         Applique la liste des services (nouveau cadre, autre service)
          algosafe dossier afficher <dossier>
          algosafe dossier ajouter <dossier> --sid <SID> --role lecteur|redacteur|coadmin [--empreinte <hex lu par la personne>] [--jusqu-au AAAA-MM-JJ]
          algosafe dossier fin-acces <dossier> --sid <SID> --date AAAA-MM-JJ|aucune
          algosafe dossier retirer <dossier> --sid <SID>
          algosafe dossier transmettre <dossier> --sid <SID>
          algosafe chiffrer <dossier> <fichier> [...] [--dans <sous-dossier>]
                                                         Dépose des fichiers chiffrés (<UUID>.sec)
          algosafe lister <dossier>                      Affiche les noms réels, sous-dossiers compris
          algosafe dechiffrer <dossier> <chemin ou UUID> --sortie <dossier>
                      [--recuperation <x.prive.json>|personnelle [--motif <texte>]]
                                                         Avec une clé de récupération (code demandé) :
                                                         un avis signé est déposé pour les administrateurs
          algosafe dossier avis <dossier>                Avis d'utilisation des clés de récupération
          algosafe versions lister <dossier> <fichier>
          algosafe versions restaurer <dossier> <fichier> <numéro>
                                                         Versions précédentes (10 gardées) ; la version remplacée reste dans l'historique
          algosafe corbeille lister|vider <dossier> [--jours 90]
          algosafe corbeille restaurer <dossier> <numéro ou nom>
                                                         Corbeille du dossier : voir, restaurer, vider (90 jours par défaut)
          algosafe dossier en-clair <dossier> [--chiffrer oui]
                                                         Fichiers déposés en clair sur le partage (et les chiffrer)
          algosafe dossier rechiffrer <dossier>          Rechiffre avec la clé actuelle après un retrait
          algosafe dossier activite <dossier> [--jours 30]
                                                         Journal d'activité signé (qui a fait quoi)
          algosafe dossier verifier <dossier>            Vérifie toutes les signatures (fichiers, versions, corbeille,
                                                         journal d'activité) sans rien modifier

        Liste des services (signée par le responsable des services) :
          algosafe services creer --pole-recuperation <x.pub.json> [--dernier-recours <x.pub.json>]
          algosafe services afficher
          algosafe services ajouter --nom <service> --cadre <SID> --empreinte <hex> --recuperation <x.pub.json>
          algosafe services cadre --nom <service> --cadre <SID> --empreinte <hex> --recuperation <x.pub.json>
          algosafe services membre --nom <service> --sid <SID> [--retirer oui]
          algosafe services pole --sid <SID> --empreinte <hex> --recuperation <x.pub.json>
                     (responsable des services sortant, ou deux responsables de service si sa clé est perdue)
          algosafe services dernier-recours --recuperation <x.pub.json>
          algosafe services epingler --empreinte <hex>   Au déploiement : épingle la liste sur ce poste (empreinte de « services creer »)
          --services <dossier>   Emplacement de la liste (défaut : .algosafe-services à côté de l'annuaire)

        Réglages du parc (signés par un installateur ; aucun accès aux dossiers) :
          algosafe parc creer                            Crée les réglages ; vous êtes le premier installateur (empreinte affichée)
          algosafe parc afficher
          algosafe parc epingler --empreinte <hex>       Ce poste suit les réglages (et les versions validées par l'installateur)
          algosafe parc regler [--sans-domaine oui|non|libre] [--hors-ligne oui|non|libre] [--hors-ligne-max 7|14|30|libre]
                               [--parano impose|interdit|libre] [--mises-a-jour oui|non|libre]
          algosafe parc exception <nom> --personnes <SID ou K-...>[,...] [mêmes options] | parc exception <nom> --retirer oui
          algosafe parc installateur ajouter --sid <SID ou K-...> --empreinte <hex lu par la personne>
          algosafe parc installateur retirer --sid <SID ou K-...>
          algosafe parc postes                           Postes qui suivent ce parc et autres parcs repérés (fiches de présence)
          algosafe parc rattacher --vers <dossier .algosafe-parc> --empreinte <hex donné par son installateur>
                                                         Les postes de ce parc passent à l'autre parc (plus de modification ensuite)
          algosafe parc reprendre --depuis <dossier .algosafe-parc>
                                                         Reprend installateurs et exceptions d'un parc rattaché à celui-ci
          --parc <dossier>       Emplacement des réglages (défaut : .algosafe-parc à côté de l'annuaire)

        Sauvegarde chiffrée et versionnée (disque USB) :
          algosafe sauvegarde faire <disque> <dossier> [...] [--forcer oui]
                                                         Instantané des dossiers (déjà chiffrés) ; arrêt si plus
                                                         de 20 % des fichiers ont changé, sauf --forcer oui
          algosafe sauvegarde lister <disque> [...]
          algosafe sauvegarde restaurer <disque> [...] --vers <dossier> [--dossier <UUID>] [--date <aaaa-mm-jj>]
                      [--code personnel]                 Combine plusieurs disques ; prend l'instantané le plus récent

        Mises à jour (sur le poste de l'éditeur uniquement, jamais dans la CI) :
          algosafe publication cle --nom <nom> --sortie <dossier>
                                                         Crée la clé de publication (phrase secrète demandée)
          algosafe publier <dossier des mises à jour> --version <x.y.z> --cle <publication.prive.json>
                      [--notes <texte>] <fichiers...>    Publie une version signée pour les agents

        Options communes :
          --annuaire <dossier>   Annuaire des clés de signature (défaut : <dossier parent>\.algosafe-annuaire)
          --simulation <SID>     Hors Windows : DPAPI-NG SIMULÉ, NON SÉCURISÉ (tests uniquement)
        """;

    public static int Main(string[] args)
    {
        try
        {
            var a = new Args(args);
            var sent = RecoveryNotices.FlushQueue();
            if (sent > 0) Console.WriteLine($"{sent} avis de récupération en attente envoyé(s) aux administrateurs.");
            switch (a.Positional(0), a.Positional(1))
            {
                case ("identite", "creer"): return CreateIdentity(a);
                case ("identite", "afficher"): return ShowIdentity(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "creer": return CreateOffDomainIdentity(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "restaurer": return RestoreOffDomainIdentity(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "protection": return ChangeOffDomainProtection(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "publier": return PublishOffDomainIdentity(a);
                case ("recuperation", "creer"): return CreateRecovery(a);
                case ("dossier", "creer"): return CreateFolder(a);
                case ("dossier", "afficher"): return ShowFolder(a);
                case ("dossier", "ajouter"): return AddMember(a);
                case ("dossier", "retirer"): return RemoveMember(a);
                case ("dossier", "fin-acces"): return SetExpiry(a);
                case ("dossier", "transmettre"): return Transfer(a);
                case ("dossier", "avis"): return ShowNotices(a);
                case ("dossier", "service"): return ApplyServices(a);
                case ("dossier", "en-clair"): return PlainFiles(a);
                case ("dossier", "rechiffrer"): return Reencrypt(a);
                case ("dossier", "activite"): return ShowActivity(a);
                case ("dossier", "verifier"): return VerifyFolder(a);
                case ("corbeille", "lister" or "restaurer" or "vider"): return Trash(a);
                case ("versions", "lister" or "restaurer"): return Versions(a);
                case ("dossier", "code-personnel"): return NewPersonalCode(a);
                case ("services", "creer"): return CreateServices(a);
                case ("services", "afficher"): return ShowServices(a);
                case ("services", "ajouter"): return EditServices(a, (l, me) => ServiceRules.AddService(l, a.Require("nom"), a.Require("cadre"),
                    VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
                case ("services", "cadre"): return EditServices(a, (l, me) => ServiceRules.ChangeCadre(l, a.Require("nom"), a.Require("cadre"),
                    VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
                case ("services", "membre"): return EditServices(a, (l, me) => ServiceRules.SetMember(l, a.Require("nom"), a.Require("sid"),
                    a.Option("retirer") is not ("oui" or "1")));
                case ("services", "dernier-recours"): return EditServices(a, (l, me) => ServiceRules.SetLastResort(l, ReadPublic(a.Require("recuperation"))));
                case ("services", "pole"): return ChangePole(a);
                case ("parc", "creer"): return CreateFleet(a);
                case ("parc", "afficher"): return ShowFleet(a);
                case ("parc", "epingler"):
                {
                    var d = FleetDirectory.PinExplicit(FleetPath(a), PinStore.Default(), a.Require("empreinte"));
                    Console.WriteLine($"Réglages du parc épinglés sur ce poste ({d.Path}, version {d.Current.Sequence}). L'agent les applique dans l'heure.");
                    return 0;
                }
                case ("parc", "regler"): return EditFleet(a, (r, k, me) => FleetRules.SetSettings(r, FleetOptions(a, r.Settings), k, me));
                case ("parc", "exception"):
                {
                    var name = a.RequirePositional(2, "nom de l'exception");
                    var existing = LoadFleet(a).Current.Exceptions.FirstOrDefault(e => string.Equals(e.Label, name, StringComparison.OrdinalIgnoreCase));
                    if (a.Option("retirer") is "oui" or "1")
                        return EditFleet(a, (r, k, me) => FleetRules.SetException(r, name, [], FleetSettings.None, k, me));
                    var sids = a.Option("personnes") is { } list ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
                        : existing?.Sids.ToList() ?? throw new ArgumentException("Option manquante : --personnes.");
                    return EditFleet(a, (r, k, me) => FleetRules.SetException(r, name, sids, FleetOptions(a, existing?.Settings ?? FleetSettings.None), k, me));
                }
                case ("parc", "installateur") when a.Positional(2) == "ajouter":
                    return EditFleet(a, (r, k, me) => FleetRules.AddInstaller(r,
                        FleetRules.InstallerFromStore(FleetIdentities(a), a.Require("sid"), a.Require("sid"), a.Require("empreinte")), k, me));
                case ("parc", "postes"): return FleetPosts(a);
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
                        throw new InvalidOperationException("Ce parc n'est pas rattaché au vôtre : seul un parc rattaché par un de ses installateurs peut être repris.");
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
                    Console.WriteLine($"Liste des services épinglée sur ce poste ({path}, version {d.Current.Sequence}).");
                    return 0;
                }
                case ("sauvegarde", "faire"): return BackupFolders(a);
                case ("sauvegarde", "lister"): return ListBackups(a);
                case ("sauvegarde", "restaurer"): return RestoreBackups(a);
                case ("publication", "cle"): return CreatePublisherKey(a);
                case ("publier", _): return Publish(a);
                case ("chiffrer", _): return EncryptFiles(a);
                case ("lister", _): return ListFiles(a);
                case ("dechiffrer", _): return DecryptFile(a);
                default: Console.WriteLine(Usage); return a.Positional(0) is null ? 0 : 2;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or ArgumentException or IOException or System.Security.Cryptography.CryptographicException)
        {
            Console.Error.WriteLine("Erreur : " + ex.Message);
            return 1;
        }
    }

    // ---------- Identité et récupération ----------

    private static int CreateIdentity(Args a)
    {
        var protector = Protector(a);
        var store = Identities(a, a.Option("annuaire") ?? throw new ArgumentException("Précisez --annuaire."));
        var record = store.Create(protector);
        Console.WriteLine($"Clé de signature créée pour {record.Sid}.");
        Console.WriteLine($"Empreinte : {Fingerprint(record.PublicKey)}");
        Console.WriteLine("Faites vérifier cette empreinte de vive voix par les administrateurs qui vous ajoutent.");
        return 0;
    }

    private static int ShowIdentity(Args a)
    {
        var protector = Protector(a);
        var record = new IdentityStore(a.Require("annuaire")).Find(protector.CurrentUserSid)
            ?? throw new InvalidOperationException("Aucune clé de signature pour ce compte dans cet annuaire.");
        if (record.Name is not null) Console.WriteLine($"Nom : {record.Name}");
        Console.WriteLine($"Compte : {record.Sid}");
        Console.WriteLine($"Empreinte : {Fingerprint(record.PublicKey)}");
        return 0;
    }

    private static int CreateOffDomainIdentity(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("L'identité sans domaine est protégée par le compte Windows : commande réservée à Windows.");
        if (PcIdentity.HasOffDomainIdentity) throw new InvalidOperationException("Ce compte a déjà une identité sans domaine sur ce poste : " + PcIdentity.DefaultFile);
        var (record, local, code) = OffDomainIdentity.Create(a.Require("nom"), new WindowsAccountKeyProtection());
        Console.WriteLine($"Identité créée : {record.Name} ({record.Sid})");
        Console.WriteLine($"Empreinte : {Fingerprint(record.PublicKey)}");
        Console.WriteLine();
        Console.WriteLine("  CODE PAPIER : " + code);
        Console.WriteLine();
        Console.WriteLine("Recopiez ce code sur papier et gardez-le en lieu sûr : il permet de retrouver votre identité sur un autre poste.");
        Console.WriteLine("Il ne sera plus jamais affiché.");
        var file = new PcIdentityFile(local, record);
        PcIdentity.Save(file);
        if (a.Option("annuaire") is { } dir) { new IdentityStore(dir).PublishOffDomain(record); Console.WriteLine("Fiche publiée dans " + dir); }
        else Console.WriteLine("La fiche sera publiée dans l'annuaire du partage à l'ouverture de votre premier dossier.");
        return 0;
    }

    private static int RestoreOffDomainIdentity(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("L'identité sans domaine est protégée par le compte Windows : commande réservée à Windows.");
        if (PcIdentity.HasOffDomainIdentity) throw new InvalidOperationException("Ce compte a déjà une identité sans domaine sur ce poste : " + PcIdentity.DefaultFile);
        var id = a.Require("id");
        var record = new IdentityStore(a.Require("annuaire")).Find(id) ?? throw new InvalidOperationException($"Aucune fiche {id} dans cet annuaire.");
        // Le code est lu au clavier, jamais en argument (il resterait dans l'historique).
        var local = OffDomainIdentity.Restore(record, Passphrase($"Code papier de {record.Name} : "), new WindowsAccountKeyProtection());
        PcIdentity.Save(new PcIdentityFile(local, record));
        Console.WriteLine($"Identité retrouvée sur ce poste : {record.Name} ({record.Sid}).");
        return 0;
    }

    private static int PublishOffDomainIdentity(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Commande réservée à Windows.");
        var file = PcIdentityFile.Load(PcIdentity.DefaultFile) ?? throw new InvalidOperationException("Pas d'identité sans domaine sur ce poste.");
        new IdentityStore(a.Require("annuaire")).PublishOffDomain(file.Public);
        Console.WriteLine($"Fiche de {file.Public.Name} ({file.Public.Sid}) publiée.");
        return 0;
    }

    private static int ChangeOffDomainProtection(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Commande réservée à Windows.");
        ILocalKeyProtection to = a.RequirePositional(3, "protection") switch
        {
            "compte-windows" => new WindowsAccountKeyProtection(),
            "tpm" => TpmKeyProtection.IsAvailable() ? new TpmKeyProtection() : throw new InvalidOperationException("Aucune puce TPM utilisable sur ce poste."),
            "cle-de-securite" => new SmartCardKeyProtection(a.Option("certificat")
                ?? SmartCardKeyProtection.Candidates() switch
                {
                    [var only] => only.Thumbprint,
                    [] => throw new InvalidOperationException("Aucune clé de sécurité trouvée (certificat RSA sur carte à puce, ex. YubiKey PIV 9d)."),
                    var many => throw new ArgumentException("Plusieurs certificats : précisez --certificat parmi " + string.Join(", ", many.Select(c => $"{c.Thumbprint} ({c.Subject})"))),
                }),
            var other => throw new ArgumentException($"Protection inconnue : {other}."),
        };
        PcIdentity.ChangeProtection(to);
        Console.WriteLine($"Clés de votre identité désormais protégées par : {to.Kind}.");
        return 0;
    }

    private static int CreateRecovery(Args a)
    {
        var name = a.Require("nom");
        var dir = a.Require("sortie");
        Directory.CreateDirectory(dir);
        var (pub, priv, code) = RecoveryKeys.Generate(name);
        var baseName = Path.Combine(dir, SafeFileName(name));
        File.WriteAllText(baseName + ".pub.json", JsonSerializer.Serialize(pub, JsonOptions));
        File.WriteAllText(baseName + ".prive.json", JsonSerializer.Serialize(priv, JsonOptions));
        Console.WriteLine($"Clé de récupération « {name} » créée :");
        Console.WriteLine($"  publique : {baseName}.pub.json   (à donner aux créateurs de dossiers)");
        Console.WriteLine($"  privée   : {baseName}.prive.json (inutilisable sans le code)");
        Console.WriteLine();
        Console.WriteLine("  CODE PAPIER : " + code);
        Console.WriteLine();
        Console.WriteLine("Recopiez ce code sur papier et remettez-le au détenteur. Il ne sera plus jamais affiché.");
        return 0;
    }

    // ---------- Dossier et liste d'accès ----------

    private static int CreateFolder(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var protector = Protector(a, folder);
        var explicitRecovery = a.Options("recuperation").Select(ReadPublic).ToList();
        var services = explicitRecovery.Count == 0 || a.Flag("personnel") ? LoadServices(a, folder) : null;
        if (!a.Flag("personnel") && explicitRecovery.Count == 0 && services is null)
            throw new ArgumentException("Aucune liste des services trouvée : précisez --services, ou donnez les clés de récupération avec --recuperation.");
        var created = FolderCreation.Create(folder, protector, Identities(a, folder), PinStore.Default(), services,
            a.Option("service"), a.Flag("personnel"), explicitRecovery);
        if (created.Service is not null && explicitRecovery.Count == 0)
            Console.WriteLine($"Service {created.Service} : récupération par {string.Join(", ", created.Recovery.Select(r => r.Label))}.");
        Console.WriteLine($"Dossier Algosafe créé ({created.FolderId}). Vous en êtes le propriétaire.");
        if (created.PersonalCode is not null) PrintPersonalCode(created.PersonalCode, created.Recovery.Count > 1);
        return 0;
    }

    private static void PrintPersonalCode(string code, bool lastResort)
    {
        Console.WriteLine();
        Console.WriteLine("  CODE PERSONNEL : " + code);
        Console.WriteLine();
        Console.WriteLine("Recopiez ce code sur papier et gardez-le chez vous : lui seul vous rendra vos fichiers si votre compte");
        Console.WriteLine("est perdu. Il ne sera plus jamais affiché." + (lastResort
            ? " La clé de dernier recours de la direction peut aussi l'ouvrir, sur une procédure écrite (vous en seriez averti)."
            : ""));
    }

    /// <summary>Nouveau code personnel : nouvelle version de clé, l'ancien code n'ouvre plus les fichiers écrits ensuite.</summary>
    private static int NewPersonalCode(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        if (journal.Current.Service is not null) throw new InvalidOperationException("Ce dossier est rattaché à un service : ses clés de récupération viennent de la liste des services.");
        if (journal.Current.Member(protector.CurrentUserSid)?.Role != Role.Owner) throw new UnauthorizedAccessException("Seul le propriétaire change le code personnel.");
        var lastResort = LoadServices(a, folder)?.Current.LastResort;
        var (pub, priv, code) = PersonalFolder.NewKey(Environment.UserName);
        using var key = Identities(a, folder).OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var recovery = PersonalFolder.Recovery(pub, lastResort);
        var (record, newRing) = FolderKeys.Rewrap(journal.Current, ring, recovery, null, null, protector, key);
        newRing.Dispose();
        journal.Append(record);
        PersonalFolder.SavePrivate(folder, priv);
        PrintPersonalCode(code, lastResort is not null);
        return 0;
    }

    private static int ShowFolder(Args a)
    {
        var journal = LoadJournal(a.RequirePositional(2, "dossier"));
        var c = journal.Current;
        Console.WriteLine($"Dossier {c.FolderId}" + (c.Service is null ? " (personnel)" : $" — service {c.Service}"));
        Console.WriteLine($"Version de clé {c.KeyVersion}, {journal.Entries.Count} entrée(s) de journal vérifiée(s).");
        Console.WriteLine("Membres :");
        foreach (var m in c.Members.OrderBy(m => m.Role))
            Console.WriteLine($"  {m.Role.ToFrench(),-18} {m.Sid}  empreinte {Fingerprint(m.SigningPublicKey)[..19]}…{(m.Expires is { } end ? $"  jusqu'au {end.LocalDateTime:dd/MM/yyyy HH:mm}" : "")}");
        Console.WriteLine("Clés de récupération :");
        foreach (var r in c.Recovery) Console.WriteLine($"  {r.Label}");
        return 0;
    }

    private static int AddMember(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var sid = a.Require("sid");
        var role = ParseRole(a.Require("role"));
        var protector = Protector(a, folder);
        var identities = Identities(a, folder);
        var member = identities.Find(sid) ?? throw new InvalidOperationException($"{sid} n'a pas encore de clé de signature dans l'annuaire.");
        if (a.Option("empreinte") is { } spoken && !FolderAccess.FingerprintMatches(member.PublicKey, spoken))
            throw new UnauthorizedAccessException($"L'empreinte de {sid} dans l'annuaire est {Fingerprint(member.PublicKey)} : elle ne correspond pas. Ne l'ajoutez pas.");
        var journal = LoadJournal(folder);
        using var key = identities.OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var until = a.Option("jusqu-au") is { } d ? EndOfDay(d) : (DateTimeOffset?)null;
        journal.Append(FolderKeys.AddMember(journal.Current, ring, sid, role, member.PublicKey, protector, key, until));
        Console.WriteLine($"{sid} : {role.ToFrench()}{(until is { } u ? $" jusqu'au {u.LocalDateTime:dd/MM/yyyy}" : "")}. Empreinte de sa clé : {Fingerprint(member.PublicKey)}");
        return 0;
    }

    /// <summary>Fin d'accès : la date donnée, à 23:59 heure locale.</summary>
    private static DateTimeOffset EndOfDay(string date)
    {
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
            throw new ArgumentException("Date attendue au format AAAA-MM-JJ.");
        var end = DateTime.SpecifyKind(day.Date.AddDays(1).AddMinutes(-1), DateTimeKind.Local);
        return new DateTimeOffset(end);
    }

    private static int SetExpiry(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var sid = a.Require("sid");
        var date = a.Require("date");
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        DateTimeOffset? until = date is "aucune" or "non" ? null : EndOfDay(date);
        journal.Append(FolderKeys.SetExpiry(journal.Current, sid, until, protector, key));
        Console.WriteLine(until is { } u ? $"{sid} : accès jusqu'au {u.LocalDateTime:dd/MM/yyyy} (retiré ensuite par l'agent d'un administrateur)." : $"{sid} : accès sans date de fin.");
        return 0;
    }

    private static int RemoveMember(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var sid = a.Require("sid");
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var (record, newRing) = FolderKeys.RemoveMember(journal.Current, ring, sid, protector, key);
        newRing.Dispose();
        journal.Append(record);
        Console.WriteLine($"{sid} retiré. Nouvelle version de clé : {record.KeyVersion}. L'agent d'un administrateur rechiffre ensuite les fichiers existants (ou : algosafe dossier rechiffrer).");
        return 0;
    }

    private static int Transfer(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        journal.Append(FolderKeys.TransferOwnership(journal.Current, a.Require("sid"), protector, key));
        Console.WriteLine("Propriété transmise. Vous êtes maintenant co-administrateur.");
        return 0;
    }

    // ---------- Fichiers ----------

    private static int EncryptFiles(Args a)
    {
        var path = a.RequirePositional(1, "dossier");
        var files = a.PositionalFrom(2);
        if (files.Count == 0) throw new ArgumentException("Aucun fichier à chiffrer.");
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        var me = journal.Current.Member(protector.CurrentUserSid);
        if (me is null || !me.Role.CanWrite()) throw new UnauthorizedAccessException("Vous n'avez pas le droit d'écrire dans ce dossier.");
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            Identities(a, path).OpenOwn(protector), protector.CurrentUserSid);
        var (_, existing) = folder.Scan();
        // --dans "Comptes rendus/2026" : sous-dossier de destination, créé au besoin.
        var target = (a.Option("dans") ?? "").Replace('\\', '/').Trim('/');
        var parent = "";
        foreach (var part in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            parent = FolderPaths.Combine(parent, part);
            if (folder.FindDirectory(parent) is null) { folder.CreateDirectory(parent); Console.WriteLine($"[dossier] {parent}"); }
        }
        foreach (var file in files)
        {
            var name = FolderPaths.Combine(target, Path.GetFileName(file));
            var known = existing.FirstOrDefault(e => FolderPaths.Same(e.Name, name));
            using var input = File.OpenRead(file);
            var entry = folder.Write(name, input, new FileInfo(file).LastWriteTimeUtc, known?.FileId, known?.VersionTag);
            Console.WriteLine($"{entry.Name} -> {Path.GetRelativePath(path, entry.SecPath)}");
        }
        return 0;
    }

    private static int ListFiles(Args a)
    {
        var path = a.RequirePositional(1, "dossier");
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), null, protector.CurrentUserSid);
        var errors = new List<string>();
        var (dirs, files) = folder.Scan(errors);
        foreach (var d in dirs.OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"[dossier] {d.Path}  ({Path.GetRelativePath(path, d.PhysicalPath)})");
        foreach (var e in files.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"{e.Name,-40} {e.Length,12:N0} o  v{e.KeyVersion}  {e.AuthorSid ?? "auteur inconnu"}  ({Path.GetRelativePath(path, e.SecPath)})");
        foreach (var err in errors) Console.WriteLine($"illisible : {err}");
        return 0;
    }

    private static int DecryptFile(Args a)
    {
        var path = a.RequirePositional(1, "dossier");
        var target = a.RequirePositional(2, "nom ou UUID").Replace('\\', '/');
        var outDir = a.Require("sortie");
        var journal = LoadJournal(path);

        FolderKeyRing ring;
        RSA? recoveryKey = null;
        string? recoveryLabel = null;
        var recoveryPath = a.Option("recuperation");
        if (recoveryPath is not null)
        {
            var priv = recoveryPath == "personnelle" ? PersonalFolder.LoadPrivate(path)
                : JsonSerializer.Deserialize<RecoveryPrivateFile>(File.ReadAllText(recoveryPath), JsonOptions)!;
            Console.Write($"Code de récupération « {priv.Label} » : ");
            var code = a.Option("code") ?? Console.ReadLine() ?? "";
            Console.WriteLine();
            recoveryKey = RecoveryKeys.Open(priv, code);
            recoveryLabel = priv.Label;
            ring = FolderKeys.UnlockWithRecovery(journal.Current, recoveryKey);
        }
        else ring = FolderKeys.Unlock(journal.Current, Protector(a, path));

        using var rsaScope = recoveryKey;
        using var folder = new SecureFolder(path, journal, ring, null, "");
        var files = folder.List();
        var entry = Guid.TryParse(Path.GetFileNameWithoutExtension(target), out var g)
            ? files.FirstOrDefault(e => e.FileId == g)
            : files.FirstOrDefault(e => FolderPaths.Same(e.Name, target))
              ?? files.SingleOrDefault(e => FolderPaths.Same(e.Leaf, target)); // nom seul, s'il est unique
        if (entry is null) throw new FileNotFoundException("Fichier introuvable : " + target);
        if (recoveryKey is not null)
        {
            // L'avis part (ou attend sur le poste) AVANT tout déchiffrement de contenu.
            var notice = RecoveryNotices.Create(journal.Current.FolderId, recoveryKey, recoveryLabel!, entry.Name, a.Option("motif"));
            Console.WriteLine(RecoveryNotices.Deliver(path, notice)
                ? "Clé de récupération utilisée : un avis signé a été déposé pour les administrateurs du dossier."
                : "Clé de récupération utilisée : dossier injoignable, l'avis partira à la prochaine utilisation de l'outil.");
        }
        Directory.CreateDirectory(outDir);
        var tmp = Path.Combine(outDir, $".{Guid.NewGuid():N}.tmp");
        RemoteEntry info;
        try
        {
            using var output = File.Create(tmp);
            info = folder.DecryptTo(entry.FileId, output);
        }
        catch { File.Delete(tmp); throw; }
        var dest = Path.Combine(outDir, SafeFileName(info.Leaf));
        File.Move(tmp, dest, overwrite: true);
        File.SetLastWriteTimeUtc(dest, info.Modified.UtcDateTime);
        Console.WriteLine($"Déchiffré : {dest} (auteur {info.AuthorSid}, signature vérifiée)");
        return 0;
    }

    private static int PlainFiles(Args a)
    {
        var path = a.RequirePositional(2, "dossier");
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        bool encrypt = a.Option("chiffrer") is "oui";
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            encrypt ? Identities(a, path).OpenOwn(protector) : null, protector.CurrentUserSid);
        var plain = folder.FindPlainFiles();
        if (plain.Count == 0) { Console.WriteLine("Aucun fichier en clair sur le partage."); return 0; }
        foreach (var p in plain)
        {
            if (encrypt) { folder.EncryptPlainFile(p); Console.WriteLine($"chiffré et retiré : {p.LogicalPath}"); }
            else Console.WriteLine($"EN CLAIR : {p.LogicalPath}  ({p.Length:N0} o, {p.PhysicalPath})");
        }
        return encrypt ? 0 : 1;
    }

    private static int ShowActivity(Args a)
    {
        var path = a.RequirePositional(2, "dossier");
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), null, protector.CurrentUserSid);
        int days = int.TryParse(a.Option("jours"), out var d) ? d : 30;
        var rejected = new List<string>();
        foreach (var e in folder.ReadActivity(DateTimeOffset.UtcNow.AddDays(-days), rejected).AsEnumerable().Reverse())
            Console.WriteLine($"{e.At.LocalDateTime:dd/MM/yyyy HH:mm}  {e.Sid}  {e.Describe()}");
        foreach (var r in rejected) Console.WriteLine($"ignoré : {r}");
        return 0;
    }

    private static int VerifyFolder(Args a)
    {
        var path = a.RequirePositional(2, "dossier");
        var protector = Protector(a, path);
        var journal = LoadJournal(path); // le journal de clés est vérifié (chaîne et signatures) au chargement
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), null, protector.CurrentUserSid);
        var r = folder.Verify();
        foreach (var p in r.Problems) Console.WriteLine($"PROBLÈME : {p}");
        Console.WriteLine($"Journal de clés : {journal.Entries.Count} entrée(s), chaîne et signatures valides.");
        Console.WriteLine($"Vérifiés : {r.Files} fichier(s), {r.Versions} version(s) précédente(s), {r.TrashFiles} fichier(s) en corbeille, {r.ActivityEntries} événement(s) d'activité.");
        Console.WriteLine(r.Ok ? "Aucun problème." : $"{r.Problems.Count} problème(s).");
        return r.Ok ? 0 : 1;
    }

    private static int Reencrypt(Args a)
    {
        var path = a.RequirePositional(2, "dossier");
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), Identities(a, path).OpenOwn(protector), protector.CurrentUserSid);
        var below = journal.RevokedBelow();
        if (below == 0) { Console.WriteLine("Aucun accès retiré : rien à rechiffrer."); return 0; }
        var r = folder.ReencryptOldFiles(below);
        foreach (var e in r.Errors) Console.WriteLine($"non rechiffré : {e}");
        Console.WriteLine($"{r.Done} élément(s) rechiffré(s) avec la clé v{journal.Current.KeyVersion} ; {r.Remaining} restant(s).");
        return r.Remaining == 0 ? 0 : 1;
    }

    private static int Versions(Args a)
    {
        var restore = a.Positional(1) == "restaurer";
        var path = a.RequirePositional(2, "dossier");
        var name = a.RequirePositional(3, "fichier").Replace('\\', '/');
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            restore ? Identities(a, path).OpenOwn(protector) : null, protector.CurrentUserSid);
        var file = folder.List().FirstOrDefault(e => FolderPaths.Same(e.Name, name))
            ?? throw new ArgumentException($"« {name} » n'est pas dans ce dossier (voir : algosafe lister).");
        var versions = folder.ListVersions(file.FileId);
        if (!restore)
        {
            if (versions.Count == 0) { Console.WriteLine("Aucune version précédente."); return 0; }
            for (int i = 0; i < versions.Count; i++)
            {
                var v = versions[i];
                Console.WriteLine($"{i + 1,3}. remplacée le {v.ReplacedAt.ToLocalTime():dd/MM/yyyy HH:mm}  {v.Length:N0} o  {v.AuthorSid}");
            }
            return 0;
        }
        var n = int.TryParse(a.RequirePositional(4, "numéro"), out var k) && k >= 1 && k <= versions.Count ? k
            : throw new ArgumentException("Numéro de version inconnu (voir : algosafe versions lister).");
        folder.RestoreVersion(file.FileId, versions[n - 1]);
        Console.WriteLine($"Version {n} remise pour {file.Name} ; la version remplacée est gardée dans l'historique.");
        return 0;
    }

    private static int Trash(Args a)
    {
        var verb = a.Positional(1)!;
        var path = a.RequirePositional(2, "dossier");
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            verb == "lister" ? null : Identities(a, path).OpenOwn(protector), protector.CurrentUserSid);
        if (verb == "vider")
        {
            var days = int.TryParse(a.Option("jours"), out var d) ? d : (int)SecureFolder.DefaultTrashRetention.TotalDays;
            Console.WriteLine($"{folder.PurgeTrash(TimeSpan.FromDays(days))} élément(s) supprimé(s) depuis plus de {days} jours retiré(s) de la corbeille.");
            return 0;
        }
        var items = folder.ListTrash();
        if (verb == "lister")
        {
            if (items.Count == 0) { Console.WriteLine("Corbeille vide."); return 0; }
            for (int i = 0; i < items.Count; i++)
            {
                var t = items[i];
                var what = t.IsDirectory ? $"[dossier, {t.Files} fichier(s)]" : $"{t.Length:N0} o";
                Console.WriteLine($"{i + 1,3}. {t.Name}  {what}  supprimé le {t.DeletedAt.ToLocalTime():dd/MM/yyyy HH:mm}{(t.DeletedBy is null ? "" : " par " + t.DeletedBy)}");
            }
            return 0;
        }
        var which = a.RequirePositional(3, "numéro ou nom");
        var item = int.TryParse(which, out var n) && n >= 1 && n <= items.Count ? items[n - 1]
            : items.FirstOrDefault(t => string.Equals(t.Name, which, StringComparison.OrdinalIgnoreCase))
              ?? throw new ArgumentException($"« {which} » n'est pas dans la corbeille (voir : algosafe corbeille lister).");
        Console.WriteLine($"Restauré : {folder.RestoreFromTrash(item)}");
        return 0;
    }

    private static int ShowNotices(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var journal = LoadJournal(folder);
        var reports = RecoveryNotices.Read(folder, journal);
        if (reports.Count == 0) { Console.WriteLine("Aucune clé de récupération n'a été utilisée sur ce dossier."); return 0; }
        foreach (var r in reports) Console.WriteLine((r.Valid ? "  " : "! ") + r.Describe());
        return reports.All(r => r.Valid) ? 0 : 1;
    }

    // ---------- Réglages du parc ----------

    private static string FleetPath(Args a)
    {
        if (a.Option("parc") is { } explicitPath) return explicitPath;
        if (a.Option("annuaire") is { } dir) return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dir))!, FleetDirectory.DefaultName);
        throw new ArgumentException("Précisez --parc <dossier des réglages du parc> (ou --annuaire).");
    }

    private static IdentityStore FleetIdentities(Args a) =>
        new(a.Option("annuaire") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(FleetPath(a)))!, ".algosafe-annuaire"));

    /// <summary>Réglages épinglés sur ce poste (l'installateur qui les a créés ici les a épinglés à la création).</summary>
    private static FleetDirectory LoadFleet(Args a)
    {
        var path = FleetPath(a);
        if (!FleetDirectory.Exists(path)) throw new DirectoryNotFoundException("Pas de réglages du parc à " + path);
        return FleetDirectory.LoadPinned(path, PinStore.Default())
            ?? throw new InvalidOperationException("Ces réglages du parc ne sont pas épinglés sur ce poste : « algosafe parc epingler --empreinte <hex> ».");
    }

    private static int CreateFleet(Args a)
    {
        var path = FleetPath(a);
        var store = FleetIdentities(a);
        var protector = Protector(a, null, store);
        using var key = store.OpenOwn(protector);
        var sid = protector.CurrentUserSid;
        var d = FleetDirectory.Create(path, FleetRules.Create(key, sid, a.Option("nom") ?? sid), PinStore.Default());
        Console.WriteLine($"Réglages du parc créés dans {path}. Vous êtes installateur.");
        Console.WriteLine($"Empreinte à donner pour chaque installation (--parc-empreinte) : {d.Fingerprint}");
        return 0;
    }

    private static int ShowFleet(Args a)
    {
        var d = LoadFleet(a);
        var r = d.Current;
        Console.WriteLine($"Réglages du parc, version {r.Sequence} ({r.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}, {r.SignerSid}) : {r.Change}");
        Console.WriteLine($"Empreinte : {d.Fingerprint}");
        foreach (var i in r.Installers) Console.WriteLine($"Installateur : {i.Name} ({i.Sid})  empreinte {Fingerprint(i.SigningKey)}");
        Console.WriteLine($"Tout le parc : {r.Settings.Describe()}");
        foreach (var e in r.Exceptions) Console.WriteLine($"Exception « {e.Label} » ({string.Join(", ", e.Sids)}) : {e.Settings.Describe()}");
        return 0;
    }

    private static int FleetPosts(Args a)
    {
        var d = LoadFleet(a);
        var parent = Path.GetDirectoryName(Path.GetFullPath(d.Path).TrimEnd('\\', '/'))!;
        var survey = FleetSurvey.Of(d.Fingerprint, Presence.List(parent, DateTimeOffset.UtcNow));
        Console.WriteLine($"{survey.Following} poste(s) suivent ce parc, {survey.WithoutFleet} sans parc (fiches de présence de {parent}, indicatif).");
        foreach (var v in survey.Versions.OrderBy(v => v.Key)) Console.WriteLine($"  agent {v.Key} : {v.Value} poste(s)");
        foreach (var (f, posts) in survey.Others)
            Console.WriteLine($"Autre parc : {f.Path}  empreinte {f.Fingerprint}  {posts} poste(s)" +
                              (f.MergedInto == d.Fingerprint ? "  (rattaché à ce parc)" : f.MergedInto is not null ? "  (rattaché à un autre parc)" : ""));
        return 0;
    }

    private static int EditFleet(Args a, Func<FleetRecord, Algosafe.Core.Signing.SigningKey, string, FleetRecord> edit)
    {
        var d = LoadFleet(a);
        var store = FleetIdentities(a);
        var protector = Protector(a, null, store);
        using var key = store.OpenOwn(protector);
        var next = edit(d.Current, key, protector.CurrentUserSid);
        d.Append(next);
        Console.WriteLine($"Réglages du parc, version {next.Sequence} : {next.Change}. Les agents les appliquent dans l'heure.");
        return 0;
    }

    /// <summary>Options --sans-domaine, --hors-ligne, --hors-ligne-max, --parano, --mises-a-jour appliquées à <paramref name="current"/>.</summary>
    internal static FleetSettings FleetOptions(Args a, FleetSettings current)
    {
        static bool? Choice(string? v, bool? keep, string yes, string no) => v switch
        {
            null => keep,
            "libre" => null,
            _ when v == yes || v == "oui" => true,
            _ when v == no || v == "non" => false,
            _ => throw new ArgumentException($"Valeur inconnue : {v} (attendu {yes}, {no} ou libre)."),
        };
        int? days = a.Option("hors-ligne-max") switch
        {
            null => current.MaxOfflineDays,
            "libre" => null,
            "7" => 7, "14" => 14, "30" => 30,
            var v => throw new ArgumentException($"Durée hors ligne maximale : 7, 14, 30 ou libre (pas {v})."),
        };
        return new FleetSettings(
            Choice(a.Option("sans-domaine"), current.OffDomain, "oui", "non"),
            Choice(a.Option("hors-ligne"), current.OfflineAllowed, "oui", "non"),
            days,
            Choice(a.Option("parano"), current.Paranoid, "impose", "interdit"),
            Choice(a.Option("mises-a-jour"), current.AutoUpdate, "oui", "non"));
    }

    // ---------- Liste des services ----------

    private static string ServicesPath(Args a, string? folder = null)
    {
        if (a.Option("services") is { } explicitPath) return explicitPath;
        if (folder is not null) return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder))!, ServiceDirectory.DefaultName);
        if (a.Option("annuaire") is { } dir) return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dir))!, ServiceDirectory.DefaultName);
        throw new ArgumentException("Précisez --services <dossier de la liste des services>.");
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
        JsonSerializer.Deserialize<RecoveryPublicKey>(File.ReadAllText(path), JsonOptions) ?? throw new InvalidDataException("Clé publique illisible : " + path);

    /// <summary>
    /// Clé de signature d'un cadre, lue dans l'annuaire : l'empreinte vérifiée de vive voix (--empreinte, 8 caractères au moins)
    /// doit correspondre, sinon une clé substituée dans l'annuaire passerait inaperçue.
    /// </summary>
    private static byte[] VerifiedKey(Args a, string sid)
    {
        var record = ServiceIdentities(a).Find(sid) ?? throw new InvalidOperationException($"{sid} n'a pas encore de clé de signature dans l'annuaire.");
        var given = new string(a.Require("empreinte").Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        var actual = Convert.ToHexString(Algosafe.Core.Signing.SigningPublicKey.FingerprintOf(record.PublicKey));
        if (given.Length < 8 || !actual.StartsWith(given, StringComparison.Ordinal))
            throw new UnauthorizedAccessException($"L'empreinte de {sid} dans l'annuaire est {Fingerprint(record.PublicKey)} : elle ne correspond pas à celle donnée.");
        return record.PublicKey;
    }

    private static int CreateServices(Args a)
    {
        var path = ServicesPath(a);
        var protector = Protector(a, path);
        using var key = ServiceIdentities(a).OpenOwn(protector);
        var lastResort = a.Option("dernier-recours") is { } lr ? ReadPublic(lr) : null;
        var directory = ServiceDirectory.Create(path, ServiceRules.Create(key, protector.CurrentUserSid, ReadPublic(a.Require("pole-recuperation")), lastResort));
        PinStore.Default().SetNamed(ServiceDirectory.PinName(path), directory.Versions[0].Hash());
        Console.WriteLine($"Liste des services créée dans {path}. Vous êtes responsable des services.");
        Console.WriteLine($"Empreinte à épingler sur chaque poste : {Convert.ToHexString(directory.Versions[0].Hash())}");
        return 0;
    }

    private static int ShowServices(Args a)
    {
        var services = LoadServices(a) ?? throw new DirectoryNotFoundException("Pas de liste des services à " + ServicesPath(a));
        var l = services.Current;
        Console.WriteLine($"Liste des services, version {l.Sequence} ({l.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}) : {l.Change}");
        Console.WriteLine($"Responsable des services : {l.PoleSid}  empreinte {Fingerprint(l.PoleSigningKey)}  récupération « {l.PoleRecovery.Label} »");
        Console.WriteLine(l.LastResort is null ? "Clé de dernier recours : aucune" : $"Clé de dernier recours : « {l.LastResort.Label} »");
        foreach (var s in l.Services.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine($"Service {s.Name}");
            Console.WriteLine($"  responsable de service : {s.CadreSid}  empreinte {Fingerprint(s.CadreSigningKey)}  récupération « {s.CadreRecovery.Label} »");
            foreach (var m in s.Members) Console.WriteLine($"  membre : {m}");
        }
        if (services.Proposal is { } p)
            Console.WriteLine($"En attente d'une seconde signature : {p.Change} (signée par {string.Join(", ", p.Signatures.Select(x => x.Sid))})");
        return 0;
    }

    private static int EditServices(Args a, Func<ServiceListRecord, string, ServiceListRecord> edit)
    {
        var services = LoadServices(a) ?? throw new DirectoryNotFoundException("Pas de liste des services à " + ServicesPath(a));
        var protector = Protector(a);
        using var key = ServiceIdentities(a).OpenOwn(protector);
        var next = ServiceRules.Sign(edit(services.Current, protector.CurrentUserSid), protector.CurrentUserSid, key);
        services.Append(next);
        Console.WriteLine($"Liste des services, version {next.Sequence} : {next.Change}.");
        Console.WriteLine("Les agents des administrateurs de dossiers appliqueront les nouvelles clés de récupération.");
        return 0;
    }

    /// <summary>Passation par le responsable des services, ou remplacement co-signé par deux responsables de service (clé de pôle perdue).</summary>
    private static int ChangePole(Args a)
    {
        var services = LoadServices(a) ?? throw new DirectoryNotFoundException("Pas de liste des services à " + ServicesPath(a));
        var protector = Protector(a);
        var me = protector.CurrentUserSid;
        using var key = ServiceIdentities(a).OpenOwn(protector);
        var sid = a.Require("sid");
        var current = services.Current;
        if (me == current.PoleSid)
            return EditServices(a, (l, _) => ServiceRules.ChangePole(l, sid, VerifiedKey(a, sid), ReadPublic(a.Require("recuperation"))));
        if (!current.Services.Any(s => s.CadreSid == me))
            throw new UnauthorizedAccessException("Seuls le responsable des services ou deux responsables de service peuvent changer le responsable des services.");
        var proposal = services.Proposal;
        var draft = ServiceRules.ChangePole(current, sid, VerifiedKey(a, sid), ReadPublic(a.Require("recuperation")));
        if (proposal is not null && proposal.PoleSid == sid && proposal.PoleSigningKey.AsSpan().SequenceEqual(draft.PoleSigningKey)
            && proposal.PoleRecovery.PublicKey.AsSpan().SequenceEqual(draft.PoleRecovery.PublicKey))
        {
            var signed = ServiceRules.Sign(proposal, me, key);
            services.Append(signed);
            Console.WriteLine($"Seconde signature apposée : {sid} est le nouveau responsable des services (version {signed.Sequence}).");
            return 0;
        }
        services.Propose(ServiceRules.Sign(draft, me, key));
        Console.WriteLine("Proposition signée. Un second responsable de service doit lancer la même commande pour la valider.");
        return 0;
    }

    /// <summary>Applique la liste des services au dossier : nouveau cadre, ou rattachement à un autre service (propriétaire).</summary>
    private static int ApplyServices(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var services = LoadServices(a, folder) ?? throw new DirectoryNotFoundException("Pas de liste des services à " + ServicesPath(a, folder));
        var protector = Protector(a, folder);
        var journal = SecureFolder.LoadJournal(folder, PinStore.Default(), services.At);
        var service = a.Option("service") ?? journal.Current.Service ?? throw new InvalidOperationException("Dossier personnel : il n'est rattaché à aucun service.");
        var list = services.Current;
        var expected = list.RecoveryFor(service) ?? throw new ArgumentException($"Service inconnu : {service}.");
        service = list.Service(service)!.Name;
        if (service == journal.Current.Service
            && FolderKeys.SameRecovery(expected.Select(r => r.PublicKey), journal.Current.Recovery.Select(r => r.PublicKey)))
        {
            Console.WriteLine("Le dossier est déjà à jour avec la liste des services.");
            return 0;
        }
        using var key = Identities(a, folder).OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var (record, newRing) = FolderKeys.Rewrap(journal.Current, ring, expected, service, list.Sequence, protector, key);
        newRing.Dispose();
        journal.Append(record);
        Console.WriteLine($"Service {service}, récupération par {string.Join(", ", expected.Select(r => r.Label))} (version de clé {record.KeyVersion}).");
        return 0;
    }

    // ---------- Sauvegarde ----------

    private static int BackupFolders(Args a)
    {
        var disk = a.RequirePositional(2, "disque");
        var folders = a.PositionalFrom(3);
        if (folders.Count == 0) throw new ArgumentException("Aucun dossier à sauvegarder.");
        int failures = 0;
        foreach (var folder in folders)
        {
            try
            {
                var protector = Protector(a, folder);
                var journal = LoadJournal(folder);
                if (journal.Current.Member(protector.CurrentUserSid) is null)
                    throw new UnauthorizedAccessException("vous n'êtes pas membre de ce dossier");
                var lastResorts = LoadServices(a, folder)?.Versions.Where(v => v.LastResort is not null).Select(v => v.LastResort!.PublicKey).ToList();
                var personal = BackupStore.PersonalKeysOf(journal.Current, lastResorts);
                var r = BackupStore.Backup(disk, folder, journal, protector, personal, force: a.Option("forcer") is "oui");
                BackupStore.WriteMarker(folder, protector.CurrentUserSid);
                Console.WriteLine($"{folder} : {r.Files} fichier(s), {r.NewObjects} nouveau(x) ({r.NewBytes:N0} o){(personal is null ? "" : ", dossier personnel")}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
                                           or InvalidOperationException or CryptographicException)
            {
                failures++;
                Console.Error.WriteLine($"{folder} : ÉCHEC ({ex.Message})");
            }
        }
        return failures == 0 ? 0 : 1;
    }

    private static int ListBackups(Args a)
    {
        foreach (var disk in a.PositionalFrom(2))
            foreach (var id in BackupStore.Folders(disk))
            {
                var snaps = BackupStore.Snapshots(disk, id);
                if (snaps.Count == 0) continue;
                var last = snaps[^1].Snapshot;
                Console.WriteLine($"{disk}  dossier {id}{(last.Personal ? " (personnel)" : "")} : {snaps.Count} instantané(s), dernier le "
                    + $"{last.Taken.ToLocalTime():dd/MM/yyyy HH:mm} par {last.Account} sur {last.Machine}");
            }
        return 0;
    }

    private static int RestoreBackups(Args a)
    {
        var disks = a.PositionalFrom(2);
        if (disks.Count == 0) throw new ArgumentException("Indiquez au moins un disque de sauvegarde.");
        var dest = a.Require("vers");
        DateTimeOffset? until = a.Option("date") is { } d ? DateTimeOffset.Parse(d).AddDays(1) : null;
        var ids = a.Option("dossier") is { } one ? [Guid.Parse(one)] : disks.SelectMany(BackupStore.Folders).Distinct().ToList();
        int restored = 0;
        foreach (var id in ids)
        {
            var latest = BackupStore.Latest(disks, id, until);
            if (latest is null) { Console.WriteLine($"{id} : aucun instantané."); continue; }
            var (disk, snap) = latest.Value;
            var target = Path.Combine(dest, id.ToString());
            RSA? code = null;
            if (snap.Personal && a.Option("code") is "personnel")
            {
                var priv = JsonSerializer.Deserialize<RecoveryPrivateFile>(File.ReadAllText(BackupStore.PersonalPrivateCopy(disk, id)), JsonOptions)!;
                Console.Write($"Code « {priv.Label} » : ");
                code = RecoveryKeys.Open(priv, Console.ReadLine() ?? "");
            }
            using (code)
            {
                try
                {
                    int n = BackupStore.Restore(disk, snap, target, snap.Personal && code is null ? Protector(a) : null, code);
                    Console.WriteLine($"{id} : {n} fichier(s) restauré(s) depuis {disk} (instantané du {snap.Taken.ToLocalTime():dd/MM/yyyy HH:mm}) dans {target}");
                    restored++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                               or CryptographicException)
                {
                    Console.Error.WriteLine($"{id} : ÉCHEC ({ex.Message})");
                }
            }
        }
        Console.WriteLine("Les dossiers restaurés sont chiffrés : replacez-les sur le partage (ou reliez-les à l'agent) pour les ouvrir.");
        return restored > 0 ? 0 : 1;
    }

    // ---------- Mises à jour signées ----------

    private static int CreatePublisherKey(Args a)
    {
        var name = a.Require("nom");
        var dir = a.Require("sortie");
        var phrase = Passphrase("Phrase secrète de la clé de publication (12 caractères au moins) : ");
        if (Environment.GetEnvironmentVariable("ALGOSAFE_PHRASE") is null && Passphrase("Confirmez la phrase secrète : ") != phrase)
            throw new ArgumentException("Les deux phrases ne sont pas identiques.");
        var (pub, priv) = Publisher.Generate(name, phrase);
        Directory.CreateDirectory(dir);
        var baseName = Path.Combine(dir, "publication");
        if (File.Exists(baseName + ".prive.json")) throw new InvalidOperationException("Une clé de publication existe déjà dans ce dossier.");
        File.WriteAllText(baseName + ".pub.json", JsonSerializer.Serialize(pub, JsonOptions));
        File.WriteAllText(baseName + ".prive.json", JsonSerializer.Serialize(priv, JsonOptions));
        Console.WriteLine($"Clé de publication créée. Empreinte : {Fingerprint(pub.PublicKey)}");
        Console.WriteLine($"  publique : {baseName}.pub.json -> à copier dans src/Algosafe.Agent/publication.pub.json (épinglée dans l'agent)");
        Console.WriteLine($"  privée   : {baseName}.prive.json -> à garder sur votre poste ou votre clé USB, jamais sur le partage ni dans le dépôt");
        return 0;
    }

    private static int Publish(Args a)
    {
        var dir = a.RequirePositional(1, "dossier des mises à jour");
        var files = a.PositionalFrom(2);
        var priv = JsonSerializer.Deserialize<PublisherPrivateFile>(File.ReadAllText(a.Require("cle")), JsonOptions)
            ?? throw new InvalidDataException("Clé de publication illisible.");
        using var key = Publisher.Open(priv, Passphrase($"Phrase secrète de « {priv.Name} » : "));
        Directory.CreateDirectory(dir);
        var m = Publisher.Publish(dir, a.Require("version"), files, a.Option("notes") ?? "", key);
        Console.WriteLine($"Version {m.Version} publiée dans {Path.Combine(dir, m.Version)} ({m.Files.Count} fichier(s), signée).");
        Console.WriteLine("Les agents l'installeront à leur prochaine vérification (toutes les heures).");
        return 0;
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
            Console.Error.WriteLine("ATTENTION : DPAPI-NG simulé, les clés sont stockées en clair. Tests uniquement.");
            return new IdentityProtector(new InsecureSimulationProtector(sim), store, null);
        }
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("DPAPI-NG n'existe que sous Windows. Ailleurs, utilisez --simulation <SID> pour tester.");
        if (PcIdentity.Own() is { } own)
            return store is not null ? PcIdentity.For(store) : new IdentityProtector(null, null, own);
        if (!PcIdentity.IsDomainJoined() && !PcIdentity.OffDomainAllowed)
            throw new InvalidOperationException("Ce poste n'est pas dans un domaine et le mode sans domaine y est désactivé (réglages de l'agent ou stratégie de l'organisation).");
        if (!PcIdentity.IsDomainJoined())
            throw new InvalidOperationException("Ce poste n'est pas dans un domaine : créez d'abord votre identité avec « algosafe identite sans-domaine creer --nom <nom> » " +
                                                "(ou retrouvez-la avec « identite sans-domaine restaurer »).");
        return new IdentityProtector(DpapiNgProtector.Create(), store, null);
    }

    private static IdentityStore Identities(Args a, string folder) =>
        new(a.Option("annuaire") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder))!, ".algosafe-annuaire"));

    private static FolderJournal LoadJournal(string folder)
    {
        // La liste des services, si elle est à côté du dossier, sert à vérifier les changements de clés de récupération.
        var servicesPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder))!, ServiceDirectory.DefaultName);
        var services = ServiceDirectory.Exists(servicesPath) ? ServiceDirectory.LoadPinned(servicesPath, PinStore.Default()) : null;
        return SecureFolder.LoadJournal(folder, PinStore.Default(), services is null ? null : services.At);
    }

    private static Role ParseRole(string s) => s.ToLowerInvariant() switch
    {
        "lecteur" => Role.Reader, "redacteur" or "rédacteur" => Role.Writer,
        "coadmin" or "co-administrateur" => Role.CoAdmin,
        _ => throw new ArgumentException("Rôle inconnu : lecteur, redacteur ou coadmin."),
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

/// <summary>Analyse minimale des arguments : positionnels et options --nom valeur (répétables).</summary>
internal sealed class Args
{
    private readonly List<string> _positional = [];
    private readonly List<(string Name, string Value)> _options = [];
    private readonly HashSet<string> _flags = [];
    /// <summary>Options sans valeur.</summary>
    private static readonly HashSet<string> FlagNames = ["personnel"];

    public Args(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal) && FlagNames.Contains(args[i][2..])) _flags.Add(args[i][2..]);
            else if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length) throw new ArgumentException($"Valeur manquante pour {args[i]}.");
                _options.Add((args[i][2..], args[++i]));
            }
            else _positional.Add(args[i]);
        }
    }

    public string? Positional(int i) => i < _positional.Count ? _positional[i] : null;
    public List<string> PositionalFrom(int i) => _positional.Skip(i).ToList();
    public string RequirePositional(int i, string what) => Positional(i) ?? throw new ArgumentException($"Argument manquant : {what}.");
    public string? Option(string name) => _options.LastOrDefault(o => o.Name == name).Value;
    public IEnumerable<string> Options(string name) => _options.Where(o => o.Name == name).Select(o => o.Value);
    public string Require(string name) => Option(name) ?? throw new ArgumentException($"Option manquante : --{name}.");
    public bool Flag(string name) => _flags.Contains(name);
}
