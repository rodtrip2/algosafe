using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Algosafe.Core.Backup;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Signing;
using Algosafe.Core.Sync;
using static Algosafe.Core.Diagnostics.SelfTestRun;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Diagnostics;

/// <summary>
/// Essais du noyau lancés sur le poste (clés, chiffrement, partage à deux, récupération, sauvegarde), avec des fichiers et une
/// deuxième personne fictifs. Rien n'est lu ni écrit hors des dossiers reçus.
/// </summary>
/// <param name="work">Dossier de travail, sur ce poste.</param>
/// <param name="share">Dossier qui joue le rôle du partage (un vrai partage réseau, si la personne en a choisi un).</param>
/// <param name="protector">Protection des clés de ce compte (DPAPI-NG en production).</param>
/// <param name="identities">Annuaire fictif, où ce compte a déjà sa fiche.</param>
/// <param name="pins">Épingles de ce compte pour les essais (jamais les vraies).</param>
public sealed class CoreSelfTest(SelfTestRun run, string work, string share, IMemberKeyProtector protector, IdentityStore identities, PinStore pins)
{
    public const int BigFileSize = 64 << 20;
    /// <summary>Nom et contenu qui ne doivent jamais apparaître en clair sur le partage.</summary>
    private const string SecretName = "Réunion d'été fictive.txt", SecretText = "Contenu fictif confidentiel : élève, œuvre, 1 250 €.";

    private readonly string _folder = Path.Combine(share, "Essai noyau");
    private RecoveryPublicKey? _recoveryPublic;
    private RecoveryPrivateFile? _recoveryPrivate;
    private string? _code;

    public void Run()
    {
        Keys();
        run.Group(T("Fichiers chiffrés", "Encrypted files"));
        if (!run.Check(T("Créer un dossier chiffré", "Create an encrypted folder"), Create))
        {
            // Sans dossier, chacun des essais suivants échouerait pour la même raison.
            run.Check(T("Essais suivants du noyau", "Following core tests"), () => throw new SelfTestSkippedException(T("le dossier chiffré n'a pas pu être créé", "the encrypted folder could not be created")));
            return;
        }
        Files();
        Sharing();
        Recovery();
        BackupAndRestore();
        run.Group(T("Contrôle final", "Final check"));
        run.Check(T("Toutes les signatures du dossier sont valides", "All signatures in the folder are valid"), () =>
        {
            using var folder = Open();
            var report = folder.Verify();
            Require(report.Ok, string.Join(" ; ", report.Problems));
            return T($"{report.Files} fichier(s), {report.Versions} version(s), {report.TrashFiles} en corbeille", $"{report.Files} file(s), {report.Versions} version(s), {report.TrashFiles} in the recycle bin");
        });
    }

    // ---------- Clés ----------

    private void Keys()
    {
        run.Group(T("Clés et identité", "Keys and identity"));
        run.Check(T("Protéger puis rouvrir une clé avec ce compte", "Protect then reopen a key with this account"), () =>
        {
            var secret = RandomNumberGenerator.GetBytes(32);
            var blob = protector.Protect(protector.CurrentUserSid, secret);
            Require(!Contains(blob, secret), T("la clé apparaît en clair dans son enveloppe", "the key appears in clear in its envelope"));
            Require(protector.TryUnprotect(blob) is { } back && back.AsSpan().SequenceEqual(secret), T("la clé relue est différente", "the key read back is different"));
            return T($"enveloppe de {blob.Length} octets", $"{blob.Length}-byte envelope");
        });
        run.Check(T("Signer et vérifier avec ma clé de signature", "Sign and verify with my signing key"), () =>
        {
            using var key = identities.OpenOwn(protector);
            return SignAndVerify(key);
        });
        run.Check(T("Signature hybride post-quantique (P-384 + ML-DSA-87)", "Post-quantum hybrid signature (P-384 + ML-DSA-87)"), () =>
        {
            using var key = SigningKey.GenerateHybrid();
            return SignAndVerify(key);
        });
        run.Check(T("Échange de clé hybride post-quantique (P-384 + ML-KEM-1024)", "Post-quantum hybrid key exchange (P-384 + ML-KEM-1024)"), () =>
        {
            var (publicKey, privateKey) = PostQuantum.GenerateKemKeyPair();
            var secret = RandomNumberGenerator.GetBytes(32);
            var blob = PostQuantum.Seal(publicKey, "essai", secret);
            Require(PostQuantum.TryOpen(privateKey, blob, "essai") is { } back && back.AsSpan().SequenceEqual(secret), T("la clé relue est différente", "the key read back is different"));
            var (_, other) = PostQuantum.GenerateKemKeyPair();
            Require(PostQuantum.TryOpen(other, blob, "essai") is null, T("une autre clé ouvre l'enveloppe", "another key opens the envelope"));
            return null;
        });
    }

    private static string? SignAndVerify(SigningKey key)
    {
        var data = Encoding.UTF8.GetBytes(SecretText);
        var signature = key.Sign(data);
        Require(SigningPublicKey.Verify(key.PublicKey, data, signature), T("signature refusée", "signature refused"));
        data[3] ^= 1;
        Require(!SigningPublicKey.Verify(key.PublicKey, data, signature), T("signature acceptée sur un texte modifié", "signature accepted on altered text"));
        return key.IsHybrid ? T("clé hybride", "hybrid key") : T("clé P-256", "P-256 key");
    }

    // ---------- Fichiers ----------

    private string? Create()
    {
        (_recoveryPublic, _recoveryPrivate, _code) = RecoveryKeys.Generate("Récupération fictive");
        FolderCreation.Create(_folder, protector, identities, pins, services: null, service: null, personal: false, explicitRecovery: [_recoveryPublic]);
        using var folder = Open();
        Require(folder.CanWrite, T("dossier créé, mais pas accessible en écriture", "folder created, but not writable"));
        return null;
    }

    private SecureFolder Open() => SecureFolder.Open(_folder, protector, identities, pins);

    private static byte[] Read(SecureFolder folder, Guid id)
    {
        var output = new MemoryStream();
        folder.DecryptTo(id, output);
        return output.ToArray();
    }

    private static RemoteEntry Write(SecureFolder folder, string name, byte[] content, RemoteEntry? replaces = null) =>
        folder.Write(name, new MemoryStream(content), DateTimeOffset.UtcNow, replaces?.FileId, replaces?.VersionTag);

    private static RemoteEntry Named(SecureFolder folder, string name) =>
        folder.List().SingleOrDefault(e => e.Name == name) ?? throw new SelfTestFailedException(T($"« {name} » introuvable sur le partage", $"\"{name}\" not found on the share"));

    private void Files()
    {
        run.Check(T("Chiffrer et relire (fichier vide, accents, tailles limites)", "Encrypt and read back (empty file, accents, boundary sizes)"), () =>
        {
            using var folder = Open();
            Write(folder, SecretName, Encoding.UTF8.GetBytes(SecretText));
            Require(Encoding.UTF8.GetString(Read(folder, Named(folder, SecretName).FileId)) == SecretText, T("contenu relu différent", "content read back differs"));
            foreach (var size in new[] { 0, 1, (1 << 20) - 1, 1 << 20, (1 << 20) + 1 })
            {
                var content = RandomNumberGenerator.GetBytes(size);
                var entry = Write(folder, $"taille-{size}.bin", content);
                Require(Read(folder, entry.FileId).AsSpan().SequenceEqual(content), T($"contenu relu différent pour {size} octets", $"content read back differs for {size} bytes"));
            }
            return null;
        });
        run.Check(T("Ni nom ni contenu en clair sur le partage", "No name or content in clear on the share"), () =>
        {
            byte[][] forbidden = [.. new[] { SecretName, SecretText }.SelectMany(s => new[] { Encoding.UTF8.GetBytes(s), Encoding.Unicode.GetBytes(s) })];
            int files = 0;
            foreach (var path in Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories))
            {
                files++;
                Require(!Path.GetRelativePath(_folder, path).Contains("fictive", StringComparison.OrdinalIgnoreCase), T("nom en clair", "name in clear"));
                var bytes = File.ReadAllBytes(path);
                Require(!forbidden.Any(f => Contains(bytes, f)), T($"texte en clair dans {Path.GetFileName(path)}", $"clear text in {Path.GetFileName(path)}"));
            }
            return T($"{files} fichiers examinés", $"{files} files examined");
        });
        run.Check(T("Fichier altéré sur le partage : refusé", "File altered on the share: refused"), () =>
        {
            using var folder = Open();
            var entry = Write(folder, "altere.txt", RandomNumberGenerator.GetBytes(5000));
            var path = folder.Locate(entry.FileId)!;
            var good = File.ReadAllBytes(path);
            var bad = (byte[])good.Clone();
            bad[^200] ^= 1;
            File.WriteAllBytes(path, bad);
            try { Refused<Exception>(() => Read(folder, entry.FileId), T("le fichier altéré a été accepté", "the altered file was accepted")); }
            finally { File.WriteAllBytes(path, good); }
            Read(folder, entry.FileId);
            return null;
        });
        run.Check(T("Versions précédentes : modifier, puis revenir en arrière", "Previous versions: change, then go back"), () =>
        {
            using var folder = Open();
            var first = Write(folder, "versions.txt", "un"u8.ToArray());
            Write(folder, "versions.txt", "deux"u8.ToArray(), first);
            var version = folder.ListVersions(first.FileId).SingleOrDefault() ?? throw new SelfTestFailedException(T("version précédente introuvable", "previous version not found"));
            folder.RestoreVersion(first.FileId, version);
            Require(Read(folder, first.FileId).AsSpan().SequenceEqual("un"u8), T("la version remise n'est pas la bonne", "the restored version is not the right one"));
            return null;
        });
        run.Check(T("Sous-dossier, déplacement, corbeille et restauration", "Subfolder, move, recycle bin and restore"), () =>
        {
            using var folder = Open();
            folder.CreateDirectory("Sous-dossier");
            var entry = Write(folder, "déplacé.txt", "déplacé"u8.ToArray());
            folder.Move(entry.FileId, "Sous-dossier/déplacé.txt");
            folder.Delete(Named(folder, "Sous-dossier/déplacé.txt").FileId);
            Require(folder.List().All(e => e.FileId != entry.FileId), T("le fichier supprimé est toujours là", "the deleted file is still there"));
            var item = folder.ListTrash().SingleOrDefault(i => i.Name == "déplacé.txt") ?? throw new SelfTestFailedException(T("fichier absent de la corbeille", "file missing from the recycle bin"));
            folder.RestoreFromTrash(item);
            Require(Read(folder, Named(folder, "Sous-dossier/déplacé.txt").FileId).AsSpan().SequenceEqual("déplacé"u8), T("contenu restauré différent", "restored content differs"));
            return null;
        });
        run.Check(T($"Gros fichier ({BigFileSize >> 20} Mo) : chiffrer, relire, comparer", $"Large file ({BigFileSize >> 20} MB): encrypt, read back, compare"), BigFile);
    }

    private string? BigFile()
    {
        var source = Path.Combine(work, "gros-fichier.bin");
        var buffer = new byte[1 << 20];
        using (var output = File.Create(source))
            for (int done = 0; done < BigFileSize; done += buffer.Length) { run.Cancel.ThrowIfCancellationRequested(); RandomNumberGenerator.Fill(buffer); output.Write(buffer); }
        try
        {
            using var folder = Open();
            byte[] expected;
            using (var input = File.OpenRead(source)) expected = SHA256.HashData(input);
            var watch = Stopwatch.StartNew();
            RemoteEntry entry;
            using (var input = File.OpenRead(source)) entry = folder.Write("gros-fichier.bin", input, DateTimeOffset.UtcNow);
            var writing = watch.Elapsed;
            run.Cancel.ThrowIfCancellationRequested();
            watch.Restart();
            using var hash = new HashingSink();
            folder.DecryptTo(entry.FileId, hash);
            var reading = watch.Elapsed;
            Require(hash.Hash().AsSpan().SequenceEqual(expected), T("contenu relu différent", "content read back differs"));
            return T($"écriture {Speed(writing)} Mo/s, lecture {Speed(reading)} Mo/s", $"writing {Speed(writing)} MB/s, reading {Speed(reading)} MB/s");
        }
        finally { File.Delete(source); }
    }

    private static string Speed(TimeSpan t) => ((BigFileSize >> 20) / Math.Max(0.001, t.TotalSeconds)).ToString("0", CultureInfo.CurrentCulture);

    // ---------- Deux personnes ----------

    private void Sharing()
    {
        run.Group(T("Partage entre deux personnes", "Sharing between two people"));
        // Deuxième personne fictive, sans domaine : ses clés ne quittent pas la mémoire de ce processus.
        var protection = new MemoryKeyProtection();
        IdentityRecord? record = null;
        OpenedIdentity? opened = null;
        try
        {
            if (!run.Check(T("Créer une deuxième personne fictive", "Create a second, fictitious person"), () =>
                {
                    (record, var local, _) = OffDomainIdentity.Create("Personne fictive", protection);
                    identities.PublishOffDomain(record);
                    opened = OffDomainIdentity.Open(local, protection);
                    return null;
                })) return;
            var other = new IdentityProtector(null, identities, opened);
            var otherPins = new PinStore(Path.Combine(work, "epingles-personne-fictive"));
            var access = new FolderAccess(() => SecureFolder.LoadJournal(_folder, pins), protector, identities);
            SecureFolder OpenAsOther() => SecureFolder.Open(_folder, other, identities, otherPins);

            run.Check(T("Non-membre : accès refusé", "Non-member: access refused"), () =>
            {
                Refused<UnauthorizedAccessException>(() => OpenAsOther().Dispose(), T("une personne non membre a ouvert le dossier", "a non-member opened the folder"));
                return null;
            });
            run.Check(T("Ajout avec une mauvaise empreinte : refusé", "Adding with a wrong fingerprint: refused"), () =>
            {
                Refused<UnauthorizedAccessException>(() => access.Add(record!.Sid, Role.Reader, new string('0', 32)), T("mauvaise empreinte acceptée", "wrong fingerprint accepted"));
                return null;
            });
            run.Check(T("Lecteur : lit, mais ne peut pas écrire", "Reader: reads, but cannot write"), () =>
            {
                access.Add(record!.Sid, Role.Reader, FolderAccess.Fingerprint(record.PublicKey));
                using var folder = OpenAsOther();
                Require(Encoding.UTF8.GetString(Read(folder, Named(folder, SecretName).FileId)) == SecretText, T("contenu lu différent", "content read differs"));
                Require(!folder.CanWrite, T("un lecteur a le droit d'écrire", "a reader is allowed to write"));
                Refused<UnauthorizedAccessException>(() => Write(folder, "interdit.txt", [1]), T("un lecteur a écrit un fichier", "a reader wrote a file"));
                return null;
            });
            run.Check(T("Rédacteur : son fichier est lu et sa signature vérifiée", "Writer: their file is read and their signature verified"), () =>
            {
                access.SetRole(record!.Sid, Role.Writer);
                using (var folder = OpenAsOther()) Write(folder, "de-l-autre.txt", "écrit par l'autre"u8.ToArray());
                using var mine = Open();
                Require(Read(mine, Named(mine, "de-l-autre.txt").FileId).AsSpan().SequenceEqual("écrit par l'autre"u8), T("contenu lu différent", "content read differs"));
                return null;
            });
            run.Check(T("Personne retirée : plus d'accès, nouvelle clé de dossier", "Person removed: no more access, new folder key"), () =>
            {
                var before = access.Current.KeyVersion;
                access.Remove(record!.Sid);
                Require(access.Current.KeyVersion > before, T("la clé du dossier n'a pas changé", "the folder key did not change"));
                Refused<UnauthorizedAccessException>(() => OpenAsOther().Dispose(), T("la personne retirée ouvre encore le dossier", "the removed person still opens the folder"));
                // L'agent d'un administrateur rechiffre ensuite les anciens fichiers, comme ici.
                using var mine = SecureFolder.Open(_folder, protector, identities, pins);
                mine.IsKnownVersion = (_, _) => true;
                var done = mine.ReencryptOldFiles(access.Current.KeyVersion);
                Require(done.Remaining == 0 && done.Errors.Count == 0, T("fichiers non rechiffrés : ", "files not re-encrypted: ") + done.Remaining + " " + string.Join(" ; ", done.Errors));
                return T($"{done.Done} élément(s) rechiffré(s)", $"{done.Done} item(s) re-encrypted");
            });
        }
        finally { opened?.Dispose(); }
    }

    // ---------- Récupération et sauvegarde ----------

    private void Recovery()
    {
        run.Group(T("Récupération", "Recovery"));
        run.Check(T("Mauvais code papier : refusé", "Wrong paper code: refused"), () =>
        {
            Refused<UnauthorizedAccessException>(() => RecoveryKeys.Open(_recoveryPrivate!, RecoveryKeys.FormatCode(RecoveryKeys.NewCode())).Dispose(), T("un autre code ouvre la clé", "another code opens the key"));
            return null;
        });
        run.Check(T("Bon code papier : les fichiers se rouvrent sans mon compte", "Right paper code: files reopen without my account"), () =>
        {
            using var key = RecoveryKeys.Open(_recoveryPrivate!, _code!);
            var journal = SecureFolder.LoadJournal(_folder, pins);
            using var folder = new SecureFolder(_folder, journal, FolderKeys.UnlockWithRecovery(journal.Current, key), null, protector.CurrentUserSid);
            Require(Encoding.UTF8.GetString(Read(folder, Named(folder, SecretName).FileId)) == SecretText, T("contenu lu différent", "content read differs"));
            return null;
        });
    }

    private void BackupAndRestore()
    {
        run.Group(T("Sauvegarde", "Backup"));
        run.Check(T("Sauvegarder, restaurer et comparer", "Back up, restore and compare"), () =>
        {
            var disk = Path.Combine(work, "disque-de-sauvegarde");
            var restored = Path.Combine(work, "dossier-restaure");
            using var folder = Open();
            var result = BackupStore.Backup(disk, _folder, folder.Journal, protector);
            BackupStore.Restore(disk, BackupStore.Snapshots(disk, result.FolderId).Single().Snapshot, restored);
            using var back = SecureFolder.Open(restored, protector, identities, pins);
            var expected = folder.List().OrderBy(e => e.FileId).ToList();
            var found = back.List().OrderBy(e => e.FileId).ToList();
            Require(expected.Select(e => (e.FileId, e.Name, e.VersionTag)).SequenceEqual(found.Select(e => (e.FileId, e.Name, e.VersionTag))), T("la liste des fichiers restaurés est différente", "the list of restored files differs"));
            Require(Encoding.UTF8.GetString(Read(back, Named(back, SecretName).FileId)) == SecretText, T("contenu restauré différent", "restored content differs"));
            return T($"{found.Count} fichier(s)", $"{found.Count} file(s)");
        });
    }

    private static bool Contains(byte[] data, byte[] part) => data.AsSpan().IndexOf(part) >= 0;

    /// <summary>Garde en mémoire les clés de la personne fictive : rien n'est écrit sur le poste, tout disparaît avec le processus.</summary>
    private sealed class MemoryKeyProtection : ILocalKeyProtection
    {
        private readonly Dictionary<Guid, byte[]> _secrets = [];
        public string Kind => "essai-memoire";
        public byte[] Protect(ReadOnlySpan<byte> secret)
        {
            var id = Guid.NewGuid();
            _secrets[id] = secret.ToArray();
            return id.ToByteArray();
        }
        public byte[] Unprotect(byte[] blob) => (byte[])_secrets[new Guid(blob)].Clone();
    }
}
