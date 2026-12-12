using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Journal de clé d'un dossier, stocké sur le partage dans <c>.algosafe/journal/000001.json</c>, <c>000002.json</c>…
/// Toutes les entrées sont conservées : un poste resté hors ligne peut vérifier toute la chaîne
/// depuis la dernière entrée qu'il connaît.
/// </summary>
public sealed class FolderJournal
{
    public const string MetaDirectory = ".algosafe";
    private readonly List<FolderKeyRecord> _entries;

    private readonly Func<long, Services.ServiceListRecord?>? _services;

    private FolderJournal(string folder, List<FolderKeyRecord> entries, Func<long, Services.ServiceListRecord?>? services = null)
    { Folder = folder; _entries = entries; _services = services; }

    public string Folder { get; }
    public IReadOnlyList<FolderKeyRecord> Entries => _entries;
    public FolderKeyRecord Current => _entries[^1];

    public static string JournalDirectory(string folder) => Path.Combine(folder, MetaDirectory, "journal");
    public static bool Exists(string folder) => Directory.Exists(JournalDirectory(folder));

    /// <summary>
    /// Version de clé en dessous de laquelle des fichiers restent lisibles par quelqu'un qui n'a plus accès : membre
    /// retiré ou devenu lecteur, ou clé de récupération remplacée (changement de cadre, passage en post-quantique), ou
    /// enveloppe d'un membre devenue post-quantique (l'ancienne, classique, reste dans le journal). 0 : aucun accès retiré. Les fichiers chiffrés
    /// avec une version inférieure sont à rechiffrer (<see cref="Sync.SecureFolder.ReencryptOldFiles"/>).
    /// </summary>
    public uint RevokedBelow()
    {
        uint below = 0;
        for (int i = 1; i < _entries.Count; i++)
        {
            var prev = _entries[i - 1];
            var next = _entries[i];
            if (next.KeyVersion <= prev.KeyVersion) continue;
            // Membre retiré, ou qui a perdu le droit d'écrire (sa clé d'alors ne doit plus servir à signer des fichiers acceptés).
            bool memberLost = prev.Members.Any(m => next.Member(m.Sid) is not { } n || (m.Role.CanWrite() && !n.Role.CanWrite()));
            bool recoveryLost = prev.Recovery.Any(r => !next.Recovery.Any(x => x.PublicKey.AsSpan().SequenceEqual(r.PublicKey)));
            // Migration post-quantique : l'ancienne enveloppe classique du membre reste dans le journal ; les fichiers
            // chiffrés avant doivent passer à la nouvelle clé pour profiter de la protection post-quantique.
            bool postQuantum = prev.Members.Any(m => !Crypto.PostQuantum.IsEnvelope(m.Envelope)
                && next.Member(m.Sid) is { } n && Crypto.PostQuantum.IsEnvelope(n.Envelope));
            if (memberLost || recoveryLost || postQuantum) below = next.KeyVersion;
        }
        return below;
    }

    /// <summary>Nombre d'entrées présentes sur le partage (pour savoir si un autre poste a modifié la liste d'accès).</summary>
    public static int CountOnDisk(string folder) => EntryFiles(JournalDirectory(folder)).Count;

    /// <summary>Entrées du journal sur le disque (« 000001.json »…), sans les copies en conflit d'un stockage en ligne.</summary>
    private static List<string> EntryFiles(string dir) =>
        Directory.GetFiles(dir, "??????.json").Where(f => Path.GetFileNameWithoutExtension(f).All(char.IsAsciiDigit)).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// Copies en conflit du journal laissées par un stockage en ligne (0.26.0) : deux administrateurs ont modifié la liste
    /// d'accès sur deux postes avant d'être synchronisés ; le fournisseur garde l'une sous le vrai nom et renomme l'autre.
    /// </summary>
    public static IReadOnlyList<string> ProviderCopies(string folder)
    {
        var dir = JournalDirectory(folder);
        return Directory.Exists(dir)
            ? Directory.GetFiles(dir).Where(f => Files.CloudStorage.IsProviderCopy(Path.GetFileName(f), out _)).Order(StringComparer.Ordinal).ToList()
            : [];
    }

    /// <summary>Range les copies en conflit du journal dans <c>.algosafe\journal-ecarte\&lt;date&gt;</c> ; renvoie leur nombre.</summary>
    public static int SetAsideProviderCopies(string folder)
    {
        var copies = ProviderCopies(folder);
        if (copies.Count == 0) return 0;
        var aside = Path.Combine(JournalMerge.AsideRoot(folder), DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + JournalMerge.ConflictSuffix);
        Directory.CreateDirectory(aside);
        foreach (var c in copies) File.Move(c, Path.Combine(aside, Path.GetFileName(c)), overwrite: true);
        return copies.Count;
    }

    /// <summary>
    /// Stockage en ligne (0.26.0) : entrées de fin de journal qui ne suivent plus la précédente, parce que le fournisseur a
    /// gardé l'entrée d'un autre poste à la place de celle qu'elles citent (ou laissé un trou). Elles sont mises de côté
    /// dans <c>journal-ecarte\&lt;date&gt;-conflit</c> pour être réunies (<see cref="JournalMerge"/>) ; renvoie leur nombre.
    /// Contrôle de structure seulement : la chaîne restante est entièrement revérifiée au chargement.
    /// </summary>
    public static int SetAsideBrokenTail(string folder)
    {
        var dir = JournalDirectory(folder);
        if (!Directory.Exists(dir)) return 0;
        var files = EntryFiles(dir);
        int broken = -1;
        byte[]? previous = null;
        for (int i = 0; i < files.Count && broken < 0; i++)
        {
            var bytes = Files.ShareLimits.ReadAllBytes(files[i], Files.ShareLimits.ChainEntry);
            if (Path.GetFileName(files[i]) != FileName(i + 1)) { broken = i; break; }
            if (previous is not null)
            {
                FolderKeyRecord record;
                try { record = FolderKeyRecord.FromJson(bytes); }
                catch (System.Text.Json.JsonException) { break; } // illisible : le chargement le signalera
                if (record.PreviousHash is null || !record.PreviousHash.AsSpan().SequenceEqual(Crypto.Primitives.Sha256(previous))) { broken = i; break; }
            }
            previous = bytes;
        }
        if (broken < 1) return 0;
        var aside = Path.Combine(JournalMerge.AsideRoot(folder), DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + JournalMerge.ConflictSuffix);
        Directory.CreateDirectory(aside);
        foreach (var f in files.Skip(broken)) File.Move(f, Path.Combine(aside, Path.GetFileName(f)), overwrite: true);
        return files.Count - broken;
    }

    /// <summary>
    /// Identifiant du dossier d'après la première entrée de son journal, sans rien vérifier (null : pas de journal
    /// lisible). Sert seulement à retrouver un dossier renommé sur le partage : il est vérifié en entier à son ouverture.
    /// </summary>
    public static Guid? FolderIdOnDisk(string folder)
    {
        try
        {
            var first = Path.Combine(JournalDirectory(folder), FileName(1));
            return File.Exists(first) ? FolderKeyRecord.FromJson(File.ReadAllBytes(first)).FolderId : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { return null; }
    }

    /// <summary>
    /// Dossier Algosafe d'identifiant <paramref name="folderId"/> rangé dans <paramref name="parent"/> (null : aucun) :
    /// un dossier renommé sur le partage, par un administrateur ou à la main, est ainsi retrouvé par les autres postes.
    /// </summary>
    public static string? FindById(string parent, Guid folderId)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(parent))
                if (!Path.GetFileName(dir).StartsWith('.') && Exists(dir) && FolderIdOnDisk(dir) == folderId) return dir;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Empreinte de la dernière entrée sur le disque : différente de celle en mémoire si un fournisseur l'a remplacée.</summary>
    public static byte[]? LastHashOnDisk(string folder)
    {
        var files = EntryFiles(JournalDirectory(folder));
        return files.Count == 0 ? null : Crypto.Primitives.Sha256(Files.ShareLimits.ReadAllBytes(files[^1], Files.ShareLimits.ChainEntry));
    }

    /// <summary>Crée le journal avec sa première entrée.</summary>
    public static FolderJournal Create(string folder, FolderKeyRecord genesis)
    {
        FolderKeys.VerifyGenesis(genesis);
        var dir = JournalDirectory(folder);
        if (Directory.Exists(dir) && Directory.EnumerateFiles(dir).Any())
            throw new InvalidOperationException(T("Ce dossier est déjà un dossier Algosafe.", "This folder is already an Algosafe folder."));
        Directory.CreateDirectory(dir);
        WriteEntry(dir, genesis);
        return new FolderJournal(folder, [genesis]);
    }

    /// <summary>
    /// Charge et vérifie toute la chaîne. <paramref name="pinnedGenesisHash"/> : empreinte de la première
    /// entrée mémorisée par le poste à la première ouverture (refus si le journal a été remplacé).
    /// </summary>
    /// <param name="journalDirectory">Autre emplacement du journal (journal gardé après le retrait du chiffrement) ; par défaut <c>.algosafe\journal</c>.</param>
    public static FolderJournal Load(string folder, byte[]? pinnedGenesisHash = null, Func<long, Services.ServiceListRecord?>? services = null, string? journalDirectory = null)
    {
        var dir = journalDirectory ?? JournalDirectory(folder);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(T("Ce dossier n'est pas un dossier Algosafe.", "This folder is not an Algosafe folder."));
        var files = EntryFiles(dir);
        if (files.Count == 0) throw new InvalidDataException(T("Journal de clé vide.", "Empty key journal."));
        var entries = new List<FolderKeyRecord>();
        for (int i = 0; i < files.Count; i++)
        {
            if (Path.GetFileName(files[i]) != FileName(i + 1)) throw new InvalidDataException(T($"Entrée {i + 1} manquante dans le journal.", $"Entry {i + 1} missing from the journal."));
            var record = FolderKeyRecord.FromJson(Files.ShareLimits.ReadAllBytes(files[i], Files.ShareLimits.ChainEntry));
            if (i == 0) FolderKeys.VerifyGenesis(record);
            else FolderKeys.VerifySuccessor(entries[^1], record, services);
            entries.Add(record);
        }
        if (pinnedGenesisHash is not null && !entries[0].Hash().AsSpan().SequenceEqual(pinnedGenesisHash))
            throw new InvalidDataException(T("Le journal de ce dossier ne correspond pas à celui mémorisé par ce poste.", "This folder's journal does not match the one remembered by this PC."));
        return new FolderJournal(folder, entries, services);
    }

    /// <summary>Ajoute une entrée après vérification ; échoue si un autre poste a écrit entre-temps.</summary>
    public void Append(FolderKeyRecord next)
    {
        FolderKeys.VerifySuccessor(Current, next, _services);
        var dir = JournalDirectory(Folder);
        WriteEntry(dir, next);
        _entries.Add(next);
    }

    /// <summary>
    /// Clé publique de l'auteur d'un fichier chiffré avec la version de clé <paramref name="keyVersion"/>, s'il avait encore
    /// le droit d'écrire dans la dernière entrée de cette version. Un rédacteur passé lecteur sans nouvelle version de clé
    /// (ancien outil en ligne de commande, ou entrée écrite à la main) ne fait donc plus accepter ses fichiers (revue du 12/12, E1).
    /// </summary>
    public byte[]? WriterKey(byte[] fingerprint, uint keyVersion) =>
        _entries.LastOrDefault(e => e.KeyVersion == keyVersion)?.Members
            .FirstOrDefault(m => m.Role.CanWrite() && m.Fingerprint.AsSpan().SequenceEqual(fingerprint))
            ?.SigningPublicKey;

    /// <summary>Nom (SID) de l'auteur correspondant à une empreinte, pour l'affichage.</summary>
    public string? AuthorSid(byte[] fingerprint) =>
        _entries.SelectMany(e => e.Members).FirstOrDefault(m => m.Fingerprint.AsSpan().SequenceEqual(fingerprint))?.Sid;

    private static string FileName(long sequence) => $"{sequence:D6}.json";

    private static void WriteEntry(string dir, FolderKeyRecord record)
    {
        var path = Path.Combine(dir, FileName(record.Sequence));
        // CreateNew : si deux administrateurs écrivent en même temps, le second échoue au lieu d'écraser.
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        fs.Write(record.ToJson());
    }
}

/// <summary>Épinglage local (poste) de la première entrée de chaque dossier ouvert.</summary>
public sealed class PinStore(string directory)
{
    public byte[]? Get(Guid folderId)
    {
        var p = Path.Combine(directory, folderId + ".pin");
        return File.Exists(p) ? Convert.FromHexString(File.ReadAllText(p).Trim()) : null;
    }

    public void Set(Guid folderId, byte[] genesisHash)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, folderId + ".pin"), Convert.ToHexString(genesisHash));
    }

    /// <summary>Épingle nommée (liste des services, clé de publication…).</summary>
    public byte[]? GetNamed(string name)
    {
        var p = Path.Combine(directory, name + ".pin");
        return File.Exists(p) ? Convert.FromHexString(File.ReadAllText(p).Trim()) : null;
    }

    public void SetNamed(string name, byte[] hash)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name + ".pin"), Convert.ToHexString(hash));
    }

    /// <summary>Retire une épingle nommée, avec la marque et les copies de sa chaîne (épingle remplacée, à reposer).</summary>
    public void RemoveNamed(string name)
    {
        File.Delete(Path.Combine(directory, name + ".pin"));
        ForgetLatest(name);
    }

    /// <summary>
    /// Marque de la dernière entrée vérifiée d'une chaîne signée (journal de clés, liste des services, réglages du parc) :
    /// seule la première entrée est épinglée, donc un journal raccourci par la suppression de ses dernières entrées reste
    /// une chaîne valide. La marque refuse ce retour en arrière (un membre retiré redeviendrait membre, un installateur
    /// retiré pourrait de nouveau signer des mises à jour…), puis avance avec la chaîne.
    /// </summary>
    /// <param name="name">Nom de la chaîne (identifiant du dossier, nom d'épingle de la liste ou du parc).</param>
    /// <param name="hashes">Empreintes des entrées vérifiées, dans l'ordre.</param>
    /// <exception cref="InvalidDataException">La chaîne est plus courte que la dernière vue sur ce poste, ou en diverge.</exception>
    public void CheckLatest(string name, IReadOnlyList<byte[]> hashes)
    {
        var p = Path.Combine(directory, name + ".derniere");
        if (File.Exists(p))
        {
            var parts = File.ReadAllText(p).Trim().Split(' ');
            if (parts.Length == 2 && long.TryParse(parts[0], out var seq) && seq >= 1)
            {
                var known = Convert.FromHexString(parts[1]);
                if (hashes.Count < seq)
                    throw new InvalidDataException(Text.Lang.T(
                        $"{hashes.Count} entrée(s) présente(s) alors que ce poste en a déjà vérifié {seq} : des entrées ont été supprimées sur le partage (retour en arrière refusé).",
                        $"{hashes.Count} entr(y/ies) present while this PC has already verified {seq}: entries were deleted on the share (rollback refused).") + RestoredHint(p));
                if (!hashes[(int)seq - 1].AsSpan().SequenceEqual(known))
                    throw new InvalidDataException(Text.Lang.T(
                        $"L'entrée {seq} ne correspond plus à celle vérifiée par ce poste : la chaîne a été remplacée sur le partage.",
                        $"Entry {seq} no longer matches the one verified by this PC: the chain was replaced on the share.") + RestoredHint(p));
                if (hashes.Count == seq) return;
            }
        }
        if (hashes.Count == 0) return;
        Directory.CreateDirectory(directory);
        var tmp = p + ".tmp";
        File.WriteAllText(tmp, $"{hashes.Count} {Convert.ToHexString(hashes[^1])}");
        File.Move(tmp, p, overwrite: true);
    }

    /// <summary>Nombre d'entrées de la chaîne <paramref name="name"/> déjà vérifiées sur ce poste (null si aucune marque).</summary>
    public long? LatestSeen(string name)
    {
        var p = Path.Combine(directory, name + ".derniere");
        if (!File.Exists(p)) return null;
        var parts = File.ReadAllText(p).Trim().Split(' ');
        return parts.Length == 2 && long.TryParse(parts[0], out var seq) && seq >= 1 ? seq : null;
    }

    /// <summary>
    /// Oublie la dernière entrée vérifiée de la chaîne (et ses copies) : la prochaine ouverture accepte la chaîne trouvée
    /// sur le partage. Seulement sur décision d'un administrateur, après une restauration (voir <see cref="ChainCopies"/>).
    /// </summary>
    public void ForgetLatest(string name)
    {
        File.Delete(Path.Combine(directory, name + ".derniere"));
        var copies = ChainCopies.CopiesDirectory(this, name);
        if (Directory.Exists(copies)) Directory.Delete(copies, recursive: true);
    }

    /// <summary>Petit fichier texte gardé avec les épingles (copie de sa propre fiche d'identité…).</summary>
    public void SaveText(string fileName, string content)
    {
        Directory.CreateDirectory(directory);
        var p = PathOf(fileName);
        File.WriteAllText(p + ".tmp", content);
        File.Move(p + ".tmp", p, overwrite: true);
    }

    public string PathOf(string fileName) => Path.Combine(directory, fileName);

    /// <summary>Fichiers gardés avec les épingles dont le nom suit <paramref name="pattern"/> (« services-*.pin »…), sans erreur si le dossier n'existe pas.</summary>
    public IReadOnlyList<string> Find(string pattern) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory, pattern).Order(StringComparer.Ordinal).ToList() : [];

    /// <summary>Dossiers gardés avec les épingles dont le nom suit <paramref name="pattern"/> (copies des chaînes…).</summary>
    public IReadOnlyList<string> FindDirectories(string pattern) =>
        Directory.Exists(directory) ? Directory.GetDirectories(directory, pattern).Order(StringComparer.Ordinal).ToList() : [];

    /// <summary>
    /// Reporte sur <paramref name="to"/> la mémoire de la chaîne <paramref name="from"/> (dernière entrée vérifiée et copies),
    /// quand la même chaîne a changé d'emplacement : sans cela, une copie raccourcie déposée au nouvel endroit passerait.
    /// Ne remplace rien de ce que <paramref name="to"/> a déjà.
    /// </summary>
    public void CopyMemory(string from, string to)
    {
        Directory.CreateDirectory(directory);
        var mark = Path.Combine(directory, from + ".derniere");
        var target = Path.Combine(directory, to + ".derniere");
        if (File.Exists(mark) && !File.Exists(target)) File.Copy(mark, target);
        var copies = ChainCopies.CopiesDirectory(this, from);
        if (!Directory.Exists(copies)) return;
        var dest = ChainCopies.CopiesDirectory(this, to);
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.GetFiles(copies, "??????.json"))
        {
            var d = Path.Combine(dest, Path.GetFileName(f));
            if (!File.Exists(d)) File.Copy(f, d);
        }
    }

    private static string RestoredHint(string markFile) => Text.Lang.T(
        $" Si le partage a été restauré depuis une sauvegarde, vérifiez la liste d'accès puis supprimez {markFile} sur ce poste.",
        $" If the share was restored from a backup, check the access list, then delete {markFile} on this PC.");

    public static PinStore Default() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe", "epingles"));
}
