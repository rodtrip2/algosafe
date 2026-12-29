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

// Fichiers d'un dossier : chiffrement, liste, déchiffrement, fichiers en clair, activité, vérification, rechiffrement, versions, corbeille, avis.
public static partial class Program
{
    // ---------- Fichiers ----------

    private static int EncryptFiles(Args a)
    {
        var path = a.RequirePositional(1, T("dossier", "folder"));
        var files = a.PositionalFrom(2);
        if (files.Count == 0) throw new ArgumentException(T("Aucun fichier à chiffrer.", "No file to encrypt."));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        var me = journal.Current.Member(protector.CurrentUserSid);
        if (me is null || !me.Role.CanWrite()) throw new UnauthorizedAccessException(T("Vous n'avez pas le droit d'écrire dans ce dossier.", "You are not allowed to write in this folder."));
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            Identities(a, path).OpenOwn(protector), protector.CurrentUserSid);
        var (_, existing) = folder.Scan();
        // --dans "Comptes rendus/2026" : sous-dossier de destination, créé au besoin.
        var target = (a.Option("dans") ?? "").Replace('\\', '/').Trim('/');
        var parent = "";
        foreach (var part in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            parent = FolderPaths.Combine(parent, part);
            if (folder.FindDirectory(parent) is null) { folder.CreateDirectory(parent); Console.WriteLine(T($"[dossier] {parent}", $"[folder] {parent}")); }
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
        var path = a.RequirePositional(1, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), null, protector.CurrentUserSid);
        var errors = new List<string>();
        var (dirs, files) = folder.Scan(errors);
        foreach (var d in dirs.OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine(T($"[dossier] {d.Path}  ({Path.GetRelativePath(path, d.PhysicalPath)})", $"[folder] {d.Path}  ({Path.GetRelativePath(path, d.PhysicalPath)})"));
        foreach (var e in files.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"{e.Name,-40} {e.Length,12:N0} {T("o", "B")}  v{e.KeyVersion}  {e.AuthorSid ?? T("auteur inconnu", "unknown author")}  ({Path.GetRelativePath(path, e.SecPath)})");
        foreach (var err in errors) Console.WriteLine(T($"illisible : {err}", $"unreadable: {err}"));
        return 0;
    }

    private static int DecryptFile(Args a)
    {
        var path = a.RequirePositional(1, T("dossier", "folder"));
        var target = a.RequirePositional(2, T("nom ou UUID", "name or UUID")).Replace('\\', '/');
        var outDir = a.Require("sortie");
        var journal = LoadJournal(path);

        FolderKeyRing ring;
        RecoveryKey? recoveryKey = null;
        string? recoveryLabel = null;
        var recoveryPath = a.Option("recuperation");
        if (recoveryPath is not null)
        {
            var priv = recoveryPath == "personnelle" ? PersonalFolder.LoadPrivate(path)
                : JsonSerializer.Deserialize<RecoveryPrivateFile>(File.ReadAllText(recoveryPath), JsonOptions)!;
            if (a.Flag("cle-de-securite"))
            {
                Console.WriteLine(T($"Clé de récupération « {priv.Label} » : branchez votre YubiKey (code PIN puis toucher).", $"Recovery key \"{priv.Label}\": plug in your YubiKey (PIN then touch)."));
                recoveryKey = RecoveryKeys.OpenWithSecurityKey(priv, SecurityKeyDevice());
            }
            else
            {
                Console.Write(T($"Code de récupération « {priv.Label} » : ", $"Recovery code \"{priv.Label}\": "));
                var code = a.Option("code") ?? Console.ReadLine() ?? "";
                Console.WriteLine();
                recoveryKey = RecoveryKeys.Open(priv, code);
            }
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
        if (entry is null) throw new FileNotFoundException(T("Fichier introuvable : ", "File not found: ") + target);
        if (recoveryKey is not null)
        {
            // L'avis part (ou attend sur le poste) AVANT tout déchiffrement de contenu.
            var notice = RecoveryNotices.Create(journal.Current.FolderId, recoveryKey, recoveryLabel!, entry.Name, a.Option("motif"));
            Console.WriteLine(RecoveryNotices.Deliver(path, notice)
                ? T("Clé de récupération utilisée : un avis signé a été déposé pour les administrateurs du dossier.", "Recovery key used: a signed notice was left for the folder's administrators.")
                : T("Clé de récupération utilisée : dossier injoignable, l'avis partira à la prochaine utilisation de l'outil.", "Recovery key used: folder unreachable, the notice will be sent the next time the tool is used."));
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
        Algosafe.Core.Files.FileMarking.Apply(dest, info.Marks);
        Console.WriteLine(T($"Déchiffré : {dest} (auteur {info.AuthorSid}, signature vérifiée)", $"Decrypted: {dest} (author {info.AuthorSid}, signature verified)"));
        return 0;
    }

    private static int PlainFiles(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        bool encrypt = a.Option("chiffrer") is "oui";
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            encrypt ? Identities(a, path).OpenOwn(protector) : null, protector.CurrentUserSid);
        var plain = folder.FindPlainFiles();
        if (plain.Count == 0) { Console.WriteLine(T("Aucun fichier en clair sur le partage.", "No unencrypted file on the share.")); return 0; }
        var batch = encrypt ? folder.StartPlainBatch() : null;
        int failed = 0;
        foreach (var p in plain)
        {
            if (encrypt)
            {
                // Un fichier refusé (ouvert ailleurs, effacement refusé par le serveur) reste en clair ; on passe au suivant.
                try { folder.EncryptPlainFile(p, null, batch); Console.WriteLine(T($"chiffré et retiré : {p.LogicalPath}", $"encrypted and removed: {p.LogicalPath}")); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                {
                    failed++;
                    Console.WriteLine(T($"RESTÉ EN CLAIR : {p.LogicalPath} : {ex.Message}", $"STILL UNENCRYPTED: {p.LogicalPath}: {ex.Message}"));
                }
            }
            else Console.WriteLine(T($"EN CLAIR : {p.LogicalPath}  ({p.Length:N0} o, {p.PhysicalPath})", $"UNENCRYPTED: {p.LogicalPath}  ({p.Length:N0} B, {p.PhysicalPath})"));
        }
        return encrypt ? (failed == 0 ? 0 : 1) : 1;
    }

    /// <summary>Dossiers Algosafe rangés dans ce dossier et chiffrés par erreur avec lui : liste, et remise en place avec --oui.</summary>
    private static int PutBackNested(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        bool apply = a.Flag("oui");
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            apply ? Identities(a, path).OpenOwn(protector) : null, protector.CurrentUserSid);
        var nested = NestedFolderRepair.Find(folder.List());
        if (nested.Count == 0) { Console.WriteLine(T("Aucun dossier Algosafe à remettre en place.", "No Algosafe folder to put back.")); return 0; }
        int failed = 0;
        foreach (var n in nested)
        {
            var target = NestedFolderRepair.TargetOf(folder, n.LogicalPath);
            if (!apply) { Console.WriteLine(T($"À REMETTRE : {n.LogicalPath} ({n.Files} fichier(s), {n.Bytes:N0} o) -> {target}", $"TO PUT BACK: {n.LogicalPath} ({n.Files} file(s), {n.Bytes:N0} B) -> {target}")); continue; }
            var r = NestedFolderRepair.Restore(folder, n);
            foreach (var (p, reason) in r.Failed) Console.WriteLine(T($"ÉCHEC : {p} : {reason}", $"FAILED: {p}: {reason}"));
            failed += r.Failed.Count;
            Console.WriteLine(T($"{n.LogicalPath} : {r.Restored} fichier(s) remis dans {target}", $"{n.LogicalPath}: {r.Restored} file(s) put back in {target}")
                + (r.Trashed ? T(" ; la copie de ce dossier-ci est dans sa corbeille.", "; the copy in this folder is in its recycle bin.") : ""));
        }
        if (!apply) Console.WriteLine(T("Relancez avec --oui pour les remettre en place.", "Run again with --oui to put them back."));
        return failed == 0 ? 0 : 1;
    }

    private static int ShowActivity(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), null, protector.CurrentUserSid);
        int days = int.TryParse(a.Option("jours"), out var d) ? d : 30;
        var rejected = new List<string>();
        foreach (var e in folder.ReadActivity(DateTimeOffset.UtcNow.AddDays(-days), rejected).AsEnumerable().Reverse())
            Console.WriteLine($"{e.At.LocalDateTime:dd/MM/yyyy HH:mm}  {e.Sid}  {e.Describe()}");
        foreach (var r in rejected) Console.WriteLine(T($"ignoré : {r}", $"ignored: {r}"));
        return 0;
    }

    private static int VerifyFolder(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path); // le journal de clés est vérifié (chaîne et signatures) au chargement
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), null, protector.CurrentUserSid);
        var r = folder.Verify();
        foreach (var p in r.Problems) Console.WriteLine(T($"PROBLÈME : {p}", $"PROBLEM: {p}"));
        Console.WriteLine(T($"Journal de clés : {journal.Entries.Count} entrée(s), chaîne et signatures valides.", $"Key journal: {journal.Entries.Count} entries, chain and signatures valid."));
        Console.WriteLine(T($"Vérifiés : {r.Files} fichier(s), {r.Versions} version(s) précédente(s), {r.TrashFiles} fichier(s) en corbeille, {r.ActivityEntries} événement(s) d'activité.", $"Verified: {r.Files} file(s), {r.Versions} previous version(s), {r.TrashFiles} file(s) in the recycle bin, {r.ActivityEntries} activity event(s)."));
        Console.WriteLine(r.Ok ? T("Aucun problème.", "No problem.") : T($"{r.Problems.Count} problème(s).", $"{r.Problems.Count} problem(s)."));
        return r.Ok ? 0 : 1;
    }

    private static int Reencrypt(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        // Versions déjà vues valides par l'agent de ce poste : les anciennes versions et la corbeille d'une personne retirée
        // ne sont rechiffrées que si ce poste les connaissait.
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), Identities(a, path).OpenOwn(protector), protector.CurrentUserSid)
            { IsKnownVersion = KnownVersions.For(journal.Current.FolderId).Contains };
        var below = journal.RevokedBelow();
        if (below == 0) { Console.WriteLine(T("Aucun accès retiré : rien à rechiffrer.", "No access removed: nothing to re-encrypt.")); return 0; }
        var r = folder.ReencryptOldFiles(below);
        foreach (var e in r.Errors) Console.WriteLine(T($"non rechiffré : {e}", $"not re-encrypted: {e}"));
        Console.WriteLine(T($"{r.Done} élément(s) rechiffré(s) avec la clé v{journal.Current.KeyVersion} ; {r.Remaining} restant(s).", $"{r.Done} item(s) re-encrypted with key v{journal.Current.KeyVersion}; {r.Remaining} remaining."));
        return r.Remaining == 0 ? 0 : 1;
    }

    private static int Versions(Args a)
    {
        var restore = a.Positional(1) == "restaurer";
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var name = a.RequirePositional(3, T("fichier", "file")).Replace('\\', '/');
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            restore ? Identities(a, path).OpenOwn(protector) : null, protector.CurrentUserSid);
        var file = folder.List().FirstOrDefault(e => FolderPaths.Same(e.Name, name))
            ?? throw new ArgumentException(T($"« {name} » n'est pas dans ce dossier (voir : algosafe lister).", $"\"{name}\" is not in this folder (see: algosafe lister)."));
        var versions = folder.ListVersions(file.FileId);
        if (!restore)
        {
            if (versions.Count == 0) { Console.WriteLine(T("Aucune version précédente.", "No previous version.")); return 0; }
            for (int i = 0; i < versions.Count; i++)
            {
                var v = versions[i];
                Console.WriteLine(T($"{i + 1,3}. remplacée le {v.ReplacedAt.ToLocalTime():dd/MM/yyyy HH:mm}  {v.Length:N0} o  {v.AuthorSid}", $"{i + 1,3}. replaced on {v.ReplacedAt.ToLocalTime():yyyy-MM-dd HH:mm}  {v.Length:N0} B  {v.AuthorSid}"));
            }
            return 0;
        }
        var n = int.TryParse(a.RequirePositional(4, T("numéro", "number")), out var k) && k >= 1 && k <= versions.Count ? k
            : throw new ArgumentException(T("Numéro de version inconnu (voir : algosafe versions lister).", "Unknown version number (see: algosafe versions lister)."));
        folder.RestoreVersion(file.FileId, versions[n - 1]);
        Console.WriteLine(T($"Version {n} remise pour {file.Name} ; la version remplacée est gardée dans l'historique.", $"Version {n} restored for {file.Name}; the replaced version is kept in the history."));
        return 0;
    }

    private static int Trash(Args a)
    {
        var verb = a.Positional(1)!;
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            verb == "lister" ? null : Identities(a, path).OpenOwn(protector), protector.CurrentUserSid);
        if (verb == "vider")
        {
            var days = int.TryParse(a.Option("jours"), out var d) ? d : (int)SecureFolder.DefaultTrashRetention.TotalDays;
            // T() reçoit ses deux textes déjà calculés : l'action doit être faite une seule fois, avant.
            var purged = folder.PurgeTrash(TimeSpan.FromDays(days));
            Console.WriteLine(T($"{purged} élément(s) supprimé(s) depuis plus de {days} jours retiré(s) de la corbeille.", $"{purged} item(s) deleted more than {days} days ago removed from the recycle bin."));
            return 0;
        }
        var items = folder.ListTrash();
        if (verb == "lister")
        {
            if (items.Count == 0) { Console.WriteLine(T("Corbeille vide.", "Recycle bin empty.")); return 0; }
            for (int i = 0; i < items.Count; i++)
            {
                var t = items[i];
                var what = t.IsDirectory ? T($"[dossier, {t.Files} fichier(s)]", $"[folder, {t.Files} file(s)]") : T($"{t.Length:N0} o", $"{t.Length:N0} B");
                Console.WriteLine(T($"{i + 1,3}. {t.Name}  {what}  supprimé le {t.DeletedAt.ToLocalTime():dd/MM/yyyy HH:mm}{(t.DeletedBy is null ? "" : " par " + t.DeletedBy)}", $"{i + 1,3}. {t.Name}  {what}  deleted on {t.DeletedAt.ToLocalTime():yyyy-MM-dd HH:mm}{(t.DeletedBy is null ? "" : " by " + t.DeletedBy)}"));
            }
            return 0;
        }
        var which = a.RequirePositional(3, T("numéro ou nom", "number or name"));
        var item = int.TryParse(which, out var n) && n >= 1 && n <= items.Count ? items[n - 1]
            : items.FirstOrDefault(t => string.Equals(t.Name, which, StringComparison.OrdinalIgnoreCase))
              ?? throw new ArgumentException(T($"« {which} » n'est pas dans la corbeille (voir : algosafe corbeille lister).", $"\"{which}\" is not in the recycle bin (see: algosafe corbeille lister)."));
        var restored = folder.RestoreFromTrash(item);
        Console.WriteLine(T($"Restauré : {restored}", $"Restored: {restored}"));
        return 0;
    }

    private static int ShowNotices(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var journal = LoadJournal(folder);
        var reports = RecoveryNotices.Read(folder, journal);
        if (reports.Count == 0) { Console.WriteLine(T("Aucune clé de récupération n'a été utilisée sur ce dossier.", "No recovery key has been used on this folder.")); return 0; }
        foreach (var r in reports) Console.WriteLine((r.Valid ? "  " : "! ") + r.Describe());
        return reports.All(r => r.Valid) ? 0 : 1;
    }
}
