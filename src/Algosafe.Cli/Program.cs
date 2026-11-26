using System.Text.Json;
using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;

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
          algosafe recuperation creer --nom <nom> --sortie <dossier>
                                                         Crée une clé de récupération et affiche son code papier
          algosafe dossier creer <dossier> --recuperation <x.pub.json> [...] [--service <nom>]
          algosafe dossier afficher <dossier>
          algosafe dossier ajouter <dossier> --sid <SID> --role lecteur|redacteur|coadmin
          algosafe dossier retirer <dossier> --sid <SID>
          algosafe dossier transmettre <dossier> --sid <SID>
          algosafe chiffrer <dossier> <fichier> [...]    Dépose des fichiers chiffrés (<UUID>.sec)
          algosafe lister <dossier>                      Affiche les noms réels
          algosafe dechiffrer <dossier> <nom ou UUID> --sortie <dossier>
                      [--recuperation <x.prive.json>]    Avec une clé de récupération (code demandé)

        Options communes :
          --annuaire <dossier>   Annuaire des clés de signature (défaut : <dossier parent>\.algosafe-annuaire)
          --simulation <SID>     Hors domaine Windows : DPAPI-NG SIMULÉ, NON SÉCURISÉ (tests uniquement)
        """;

    public static int Main(string[] args)
    {
        try
        {
            var a = new Args(args);
            switch (a.Positional(0), a.Positional(1))
            {
                case ("identite", "creer"): return CreateIdentity(a);
                case ("recuperation", "creer"): return CreateRecovery(a);
                case ("dossier", "creer"): return CreateFolder(a);
                case ("dossier", "afficher"): return ShowFolder(a);
                case ("dossier", "ajouter"): return AddMember(a);
                case ("dossier", "retirer"): return RemoveMember(a);
                case ("dossier", "transmettre"): return Transfer(a);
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
        var protector = Protector(a);
        var recovery = a.Options("recuperation")
            .Select(p => JsonSerializer.Deserialize<RecoveryPublicKey>(File.ReadAllText(p), JsonOptions)!).ToList();
        if (recovery.Count == 0) throw new ArgumentException("Au moins une clé de récupération (--recuperation) est obligatoire.");
        using var key = Identities(a, folder).OpenOwn(protector);
        Directory.CreateDirectory(folder);
        var (record, ring) = FolderKeys.Create(protector, key, recovery, a.Option("service"));
        ring.Dispose();
        var journal = FolderJournal.Create(folder, record);
        PinStore.Default().Set(record.FolderId, journal.Entries[0].Hash());
        Console.WriteLine($"Dossier Algosafe créé ({record.FolderId}). Vous en êtes le propriétaire.");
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
            Console.WriteLine($"  {m.Role.ToFrench(),-18} {m.Sid}  empreinte {Fingerprint(m.SigningPublicKey)[..19]}…");
        Console.WriteLine("Clés de récupération :");
        foreach (var r in c.Recovery) Console.WriteLine($"  {r.Label}");
        return 0;
    }

    private static int AddMember(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var sid = a.Require("sid");
        var role = ParseRole(a.Require("role"));
        var protector = Protector(a);
        var identities = Identities(a, folder);
        var member = identities.Find(sid) ?? throw new InvalidOperationException($"{sid} n'a pas encore de clé de signature dans l'annuaire.");
        var journal = LoadJournal(folder);
        using var key = identities.OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, sid, role, member.PublicKey, protector, key));
        Console.WriteLine($"{sid} : {role.ToFrench()}. Empreinte de sa clé : {Fingerprint(member.PublicKey)}");
        return 0;
    }

    private static int RemoveMember(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var sid = a.Require("sid");
        var protector = Protector(a);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var (record, newRing) = FolderKeys.RemoveMember(journal.Current, ring, sid, protector, key);
        newRing.Dispose();
        journal.Append(record);
        Console.WriteLine($"{sid} retiré. Nouvelle version de clé : {record.KeyVersion}. Les fichiers existants ne sont pas re-chiffrés.");
        return 0;
    }

    private static int Transfer(Args a)
    {
        var folder = a.RequirePositional(2, "dossier");
        var protector = Protector(a);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        journal.Append(FolderKeys.TransferOwnership(journal.Current, a.Require("sid"), protector, key));
        Console.WriteLine("Propriété transmise. Vous êtes maintenant co-administrateur.");
        return 0;
    }

    // ---------- Fichiers ----------

    private static int EncryptFiles(Args a)
    {
        var folder = a.RequirePositional(1, "dossier");
        var files = a.PositionalFrom(2);
        if (files.Count == 0) throw new ArgumentException("Aucun fichier à chiffrer.");
        var protector = Protector(a);
        var journal = LoadJournal(folder);
        var me = journal.Current.Member(protector.CurrentUserSid);
        if (me is null || !me.Role.CanWrite()) throw new UnauthorizedAccessException("Vous n'avez pas le droit d'écrire dans ce dossier.");
        using var key = Identities(a, folder).OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var existing = Index(folder, ring);
        foreach (var path in files)
        {
            var name = Path.GetFileName(path);
            var info = new FileInfo(path);
            Guid? id = existing.TryGetValue(name, out var known) ? known : null;
            var tmp = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
            using (var input = File.OpenRead(path))
            using (var output = File.Create(tmp))
                id = EncryptedFile.Encrypt(input, output, new FileMetadata(name, info.Length, info.LastWriteTimeUtc),
                    ring.Current, ring.CurrentVersion, key, id);
            File.Move(tmp, Path.Combine(folder, $"{id}.sec"), overwrite: true);
            Console.WriteLine($"{name} -> {id}.sec");
        }
        return 0;
    }

    private static int ListFiles(Args a)
    {
        var folder = a.RequirePositional(1, "dossier");
        var protector = Protector(a);
        var journal = LoadJournal(folder);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        foreach (var path in Directory.GetFiles(folder, "*.sec").Order())
        {
            try
            {
                using var s = File.OpenRead(path);
                var info = EncryptedFile.ReadInfo(s, ring.ForVersion);
                var author = journal.AuthorSid(info.AuthorFingerprint) ?? "auteur inconnu";
                Console.WriteLine($"{info.Metadata.Name,-40} {info.Metadata.Length,12:N0} o  v{info.FolderKeyVersion}  {author}  ({Path.GetFileName(path)})");
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
            {
                Console.WriteLine($"{Path.GetFileName(path)} : illisible ({ex.Message})");
            }
        }
        return 0;
    }

    private static int DecryptFile(Args a)
    {
        var folder = a.RequirePositional(1, "dossier");
        var target = a.RequirePositional(2, "nom ou UUID");
        var outDir = a.Require("sortie");
        var journal = LoadJournal(folder);

        FolderKeyRing ring;
        var recoveryPath = a.Option("recuperation");
        if (recoveryPath is not null)
        {
            var priv = JsonSerializer.Deserialize<RecoveryPrivateFile>(File.ReadAllText(recoveryPath), JsonOptions)!;
            Console.Write($"Code de récupération « {priv.Label} » : ");
            var code = a.Option("code") ?? Console.ReadLine() ?? "";
            using var rsa = RecoveryKeys.Open(priv, code);
            ring = FolderKeys.UnlockWithRecovery(journal.Current, rsa);
            Console.WriteLine();
            Console.WriteLine("Clé de récupération utilisée : les administrateurs du dossier en seront avertis (à venir dans l'agent).");
        }
        else ring = FolderKeys.Unlock(journal.Current, Protector(a));

        using (ring)
        {
            var path = Guid.TryParse(Path.GetFileNameWithoutExtension(target), out var g)
                ? Path.Combine(folder, $"{g}.sec")
                : Path.Combine(folder, $"{(Index(folder, ring).TryGetValue(target, out var id) ? id : throw new FileNotFoundException("Fichier introuvable : " + target))}.sec");
            Directory.CreateDirectory(outDir);
            var tmp = Path.Combine(outDir, $".{Guid.NewGuid():N}.tmp");
            FileInfoSec info;
            try
            {
                using (var input = File.OpenRead(path))
                using (var output = File.Create(tmp))
                    info = EncryptedFile.Decrypt(input, output, ring.ForVersion, fp => journal.WriterKey(fp, ReadKeyVersion(path)));
            }
            catch { File.Delete(tmp); throw; }
            var dest = Path.Combine(outDir, SafeFileName(info.Metadata.Name));
            File.Move(tmp, dest, overwrite: true);
            File.SetLastWriteTimeUtc(dest, info.Metadata.Modified.UtcDateTime);
            Console.WriteLine($"Déchiffré : {dest} (auteur {journal.AuthorSid(info.AuthorFingerprint)}, signature vérifiée)");
        }
        return 0;
    }

    // ---------- Utilitaires ----------

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static IMemberKeyProtector Protector(Args a)
    {
        var sim = a.Option("simulation");
        if (sim is not null)
        {
            Console.Error.WriteLine("ATTENTION : DPAPI-NG simulé, les clés sont stockées en clair. Tests uniquement.");
            return new InsecureSimulationProtector(sim);
        }
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("DPAPI-NG n'existe que sous Windows. Hors domaine, utilisez --simulation <SID> pour tester.");
        return new DpapiNgProtector();
    }

    private static IdentityStore Identities(Args a, string folder) =>
        new(a.Option("annuaire") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder))!, ".algosafe-annuaire"));

    private static FolderJournal LoadJournal(string folder)
    {
        var pins = PinStore.Default();
        var unpinned = FolderJournal.Load(folder);
        var pinned = pins.Get(unpinned.Current.FolderId);
        if (pinned is null)
        {
            pins.Set(unpinned.Current.FolderId, unpinned.Entries[0].Hash());
            return unpinned;
        }
        return FolderJournal.Load(folder, pinned);
    }

    /// <summary>Nom réel -> identifiant, pour les fichiers lisibles du dossier.</summary>
    private static Dictionary<string, Guid> Index(string folder, FolderKeyRing ring)
    {
        var index = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.GetFiles(folder, "*.sec"))
        {
            try
            {
                using var s = File.OpenRead(path);
                var info = EncryptedFile.ReadInfo(s, ring.ForVersion);
                index[info.Metadata.Name] = info.FileId;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException) { }
        }
        return index;
    }

    private static uint ReadKeyVersion(string path)
    {
        using var s = File.OpenRead(path);
        var b = new byte[28];
        s.ReadExactly(b);
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(24));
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

    public Args(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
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
}
