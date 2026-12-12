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

// Commandes « dossier » : création, code personnel, affichage, renommage, déplacement, passage post-quantique.
public static partial class Program
{
    // ---------- Dossier et liste d'accès ----------

    private static int CreateFolder(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, folder);
        var explicitRecovery = a.Options("recuperation").Select(ReadPublic).ToList();
        var services = explicitRecovery.Count == 0 || a.Flag("personnel") ? LoadServices(a, folder) : null;
        if (!a.Flag("personnel") && explicitRecovery.Count == 0 && services is null)
            throw new ArgumentException(T("Aucune liste des services trouvée : précisez --services, ou donnez les clés de récupération avec --recuperation.", "No department list found: specify --services, or give the recovery keys with --recuperation."));
        var created = FolderCreation.Create(folder, protector, Identities(a, folder), PinStore.Default(), services,
            a.Option("service"), a.Flag("personnel"), explicitRecovery);
        if (created.Service is not null && explicitRecovery.Count == 0)
            Console.WriteLine(T($"Service {created.Service} : récupération par {string.Join(", ", created.Recovery.Select(r => r.Label))}.", $"Department {created.Service}: recovery by {string.Join(", ", created.Recovery.Select(r => r.Label))}."));
        Console.WriteLine(T($"Dossier Algosafe créé ({created.FolderId}). Vous en êtes le propriétaire.", $"Algosafe folder created ({created.FolderId}). You are its owner."));
        if (created.PersonalCode is not null) PrintPersonalCode(created.PersonalCode, created.Recovery.Count > 1);
        return 0;
    }

    private static void PrintPersonalCode(string code, bool lastResort)
    {
        Console.WriteLine();
        Console.WriteLine(T("  CODE PERSONNEL : ", "  PERSONAL CODE: ") + code);
        Console.WriteLine();
        Console.WriteLine(T("Recopiez ce code sur papier et gardez-le chez vous : lui seul vous rendra vos fichiers si votre compte", "Write this code down on paper and keep it at home: only it will give you back your files if your account"));
        Console.WriteLine(T("est perdu. Il ne sera plus jamais affiché.", "is lost. It will never be shown again.") + (lastResort
            ? T(" La clé de dernier recours de la direction peut aussi l'ouvrir, sur une procédure écrite (vous en seriez averti).", " Management's last-resort key can also open it, under a written procedure (you would be told).")
            : ""));
    }

    /// <summary>Nouveau code personnel : nouvelle version de clé, l'ancien code n'ouvre plus les fichiers écrits ensuite.</summary>
    private static int NewPersonalCode(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        if (journal.Current.Service is not null) throw new InvalidOperationException(T("Ce dossier est rattaché à un service : ses clés de récupération viennent de la liste des services.", "This folder belongs to a department: its recovery keys come from the department list."));
        if (journal.Current.Member(protector.CurrentUserSid)?.Role != Role.Owner) throw new UnauthorizedAccessException(T("Seul le propriétaire change le code personnel.", "Only the owner can change the personal code."));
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
        var journal = LoadJournal(a.RequirePositional(2, T("dossier", "folder")));
        var c = journal.Current;
        Console.WriteLine(T($"Dossier {c.FolderId}", $"Folder {c.FolderId}") + (c.Service is null ? T(" (personnel)", " (personal)") : T($" — service {c.Service}", $" — department {c.Service}")));
        Console.WriteLine(T($"Version de clé {c.KeyVersion}, {journal.Entries.Count} entrée(s) de journal vérifiée(s).", $"Key version {c.KeyVersion}, {journal.Entries.Count} journal entries verified."));
        Console.WriteLine(T("Membres :", "Members:"));
        foreach (var m in c.Members.OrderBy(m => m.Role))
            Console.WriteLine($"  {m.Role.ToDisplay(),-18} {m.Sid}  {T("empreinte", "fingerprint")} {Fingerprint(m.SigningPublicKey)[..19]}…{(m.Expires is { } end ? T($"  jusqu'au {end.LocalDateTime:dd/MM/yyyy HH:mm}", $"  until {end.LocalDateTime:yyyy-MM-dd HH:mm}") : "")}");
        Console.WriteLine(T("Clés de récupération :", "Recovery keys:"));
        foreach (var r in c.Recovery) Console.WriteLine($"  {r.Label}");
        return 0;
    }

    /// <summary>Renomme un dossier : nom signé dans le journal, puis dossier du partage renommé (les agents suivent).</summary>
    private static int RenameFolder(Args a)
    {
        var folder = Path.GetFullPath(a.RequirePositional(2, T("dossier", "folder"))).TrimEnd('\\', '/');
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        var name = FolderKeys.CheckName(a.Require("nom"));
        var target = Path.Combine(Path.GetDirectoryName(folder)!, name);
        if (!string.Equals(target, folder, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target))
            throw new IOException(T("Un autre dossier porte déjà ce nom.", "Another folder already has this name."));
        journal.Append(FolderKeys.Rename(journal.Current, name, protector, key));
        Console.WriteLine(T($"Nom « {name} » signé dans le journal.", $"Name \"{name}\" signed in the journal."));
        if (!string.Equals(target, folder, StringComparison.Ordinal))
        {
            try { Directory.Move(folder, target); Console.WriteLine(T($"Dossier renommé : {target}", $"Folder renamed: {target}")); }
            catch (IOException ex)
            {
                Console.Error.WriteLine(T($"Dossier du partage non renommé ({ex.Message}) : l'agent d'un administrateur le renommera plus tard.",
                    $"Share folder not renamed ({ex.Message}): an administrator's agent will rename it later."));
            }
        }
        return 0;
    }

    /// <summary>Qui peut renommer ou déplacer le dossier (0.39.0), et emplacement actuel fixé.</summary>
    private static int SetMoveControl(Args a)
    {
        var folder = Path.GetFullPath(a.RequirePositional(2, T("dossier", "folder"))).TrimEnd('\\', '/');
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        var control = a.Require("qui").ToLowerInvariant();
        var movers = a.Option("sid") is { } sids ? sids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : null;
        var location = Algosafe.Core.Sync.FolderLocation.KeyOf(folder, Algosafe.Core.Files.CloudStorage.Roots().Select(r => r.Path));
        journal.Append(FolderKeys.SetMoveControl(journal.Current, control, movers, location, protector, key));
        Console.WriteLine(T($"Règle « {control} » signée dans le journal.", $"Rule \"{control}\" signed in the journal."));
        Console.WriteLine(location is null
            ? T("Emplacement non fixé (dossier local) : les déplacements restent suivis.", "Location not fixed (local folder): moves are still followed.")
            : T($"Emplacement fixé : {location}", $"Location fixed: {location}"));
        return 0;
    }

    /// <summary>Migration post-quantique d'un dossier (administrateur) : nouvelle version de clé si utile, puis rechiffrement.</summary>
    private static int UpgradeFolderPostQuantum(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var access = FolderAccessFor(a, path);
        var protector = Protector(a, path);
        var who = FolderKeys.PostQuantumUpgradable(access.Current, protector).Select(m => m.Sid).ToList();
        if (access.UpgradeToPostQuantum() is { } record)
            Console.WriteLine(T($"Nouvelle version de clé {record.KeyVersion} : enveloppe post-quantique pour {string.Join(", ", who)}.", $"New key version {record.KeyVersion}: post-quantum envelope for {string.Join(", ", who)}."));
        else Console.WriteLine(T("Aucun membre de plus ne peut recevoir une enveloppe post-quantique.", "No further member can receive a post-quantum envelope."));
        var (done, total) = FolderKeys.PostQuantumCoverage(LoadJournal(path).Current);
        Console.WriteLine(T($"Protection post-quantique : {done} enveloppe(s) sur {total} (membres et clés de récupération).", $"Post-quantum protection: {done} envelope(s) out of {total} (members and recovery keys)."));
        return Reencrypt(a);
    }
}
