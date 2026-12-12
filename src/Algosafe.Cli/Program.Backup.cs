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

// Commandes « sauvegarde » : instantanés sur disque, liste, restauration.
public static partial class Program
{
    // ---------- Sauvegarde ----------

    private static int BackupFolders(Args a)
    {
        var disk = a.RequirePositional(2, T("disque", "drive"));
        var folders = a.PositionalFrom(3);
        if (folders.Count == 0) throw new ArgumentException(T("Aucun dossier à sauvegarder.", "No folder to back up."));
        int failures = 0;
        foreach (var folder in folders)
        {
            try
            {
                var protector = Protector(a, folder);
                var journal = LoadJournal(folder);
                if (journal.Current.Member(protector.CurrentUserSid) is null)
                    throw new UnauthorizedAccessException(T("vous n'êtes pas membre de ce dossier", "you are not a member of this folder"));
                var lastResorts = LoadServices(a, folder)?.Versions.Where(v => v.LastResort is not null).Select(v => v.LastResort!.PublicKey).ToList();
                var personal = BackupStore.PersonalKeysOf(journal.Current, lastResorts);
                var r = BackupStore.Backup(disk, folder, journal, protector, personal, force: a.Option("forcer") is "oui");
                BackupStore.WriteMarker(folder, protector.CurrentUserSid);
                Console.WriteLine(T($"{folder} : {r.Files} fichier(s), {r.NewObjects} nouveau(x) ({r.NewBytes:N0} o){(personal is null ? "" : ", dossier personnel")}.", $"{folder}: {r.Files} file(s), {r.NewObjects} new ({r.NewBytes:N0} B){(personal is null ? "" : ", personal folder")}."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
                                           or InvalidOperationException or CryptographicException)
            {
                failures++;
                Console.Error.WriteLine(T($"{folder} : ÉCHEC ({ex.Message})", $"{folder}: FAILED ({ex.Message})"));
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
                Console.WriteLine(T($"{disk}  dossier {id}{(last.Personal ? " (personnel)" : "")} : {snaps.Count} instantané(s), dernier le "
                    + $"{last.Taken.ToLocalTime():dd/MM/yyyy HH:mm} par {last.Account} sur {last.Machine}",
                    $"{disk}  folder {id}{(last.Personal ? " (personal)" : "")}: {snaps.Count} snapshot(s), latest on "
                    + $"{last.Taken.ToLocalTime():yyyy-MM-dd HH:mm} by {last.Account} on {last.Machine}"));
            }
        return 0;
    }

    private static int RestoreBackups(Args a)
    {
        var disks = a.PositionalFrom(2);
        if (disks.Count == 0) throw new ArgumentException(T("Indiquez au moins un disque de sauvegarde.", "Give at least one backup drive."));
        var dest = a.Require("vers");
        DateTimeOffset? until = a.Option("date") is { } d ? DateTimeOffset.Parse(d).AddDays(1) : null;
        var ids = a.Option("dossier") is { } one ? [Guid.Parse(one)] : disks.SelectMany(BackupStore.Folders).Distinct().ToList();
        int restored = 0;
        foreach (var id in ids)
        {
            var latest = BackupStore.Latest(disks, id, until);
            if (latest is null) { Console.WriteLine(T($"{id} : aucun instantané.", $"{id}: no snapshot.")); continue; }
            var (disk, snap) = latest.Value;
            var target = Path.Combine(dest, id.ToString());
            RecoveryKey? code = null;
            if (snap.Personal && a.Option("code") is "personnel")
            {
                var priv = JsonSerializer.Deserialize<RecoveryPrivateFile>(File.ReadAllText(BackupStore.PersonalPrivateCopy(disk, id)), JsonOptions)!;
                Console.Write(T($"Code « {priv.Label} » : ", $"Code \"{priv.Label}\": "));
                code = RecoveryKeys.Open(priv, Console.ReadLine() ?? "");
            }
            using (code)
            {
                try
                {
                    int n = BackupStore.Restore(disk, snap, target, snap.Personal && code is null ? Protector(a) : null, code);
                    Console.WriteLine(T($"{id} : {n} fichier(s) restauré(s) depuis {disk} (instantané du {snap.Taken.ToLocalTime():dd/MM/yyyy HH:mm}) dans {target}", $"{id}: {n} file(s) restored from {disk} (snapshot of {snap.Taken.ToLocalTime():yyyy-MM-dd HH:mm}) to {target}"));
                    restored++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                               or CryptographicException)
                {
                    Console.Error.WriteLine(T($"{id} : ÉCHEC ({ex.Message})", $"{id}: FAILED ({ex.Message})"));
                }
            }
        }
        Console.WriteLine(T("Les dossiers restaurés sont chiffrés : replacez-les sur le partage (ou reliez-les à l'agent) pour les ouvrir.", "The restored folders are encrypted: put them back on the share (or link them to the agent) to open them."));
        return restored > 0 ? 0 : 1;
    }
}
