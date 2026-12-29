using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using Algosafe.Core.Text;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Sync;

/// <summary>Un fichier chiffré du partage, vu avec la clé : chemin réel, taille, date, étiquette de version.</summary>
/// <param name="Name">Chemin réel relatif au dossier, séparé par « / » (« Comptes rendus/janvier.docx »).</param>
/// <param name="ParentId">Sous-dossier qui le contient (null : à la racine du dossier).</param>
public sealed record RemoteEntry(Guid FileId, string Name, long Length, DateTimeOffset Modified,
    uint KeyVersion, string? AuthorSid, string VersionTag, string SecPath, Guid? ParentId = null, string? ReencryptedFrom = null,
    long? Revision = null, FileMarks? Marks = null)
{
    public string Leaf => FolderPaths.Leaf(Name);
}

/// <summary>Un sous-dossier chiffré du partage : un répertoire &lt;UUID&gt; dont le nom réel est chiffré.</summary>
/// <summary>Version précédente d'un fichier, gardée dans <c>.algosafe\versions\&lt;id&gt;</c> (les 10 dernières).</summary>
public sealed record FileVersion(DateTimeOffset ReplacedAt, long Length, DateTimeOffset Modified, string? AuthorSid, string PhysicalPath);

/// <summary>Élément de la corbeille d'un dossier : fichier ou sous-dossier supprimé, avec son contenu.</summary>
public sealed record TrashItem(string Key, bool IsDirectory, string Name, long Length, int Files, DateTimeOffset DeletedAt,
    string? DeletedBy, Guid? OriginalParent, string PhysicalPath);

public sealed record RemoteDirectory(Guid DirId, string Path, Guid? ParentId, string VersionTag, string PhysicalPath)
{
    public string Leaf => FolderPaths.Leaf(Path);
}

/// <summary>Le fichier .sec a changé sur le partage depuis la version attendue.</summary>
/// <summary>Fichier ouvert sur un poste (marque signée déposée par son agent).</summary>
/// <summary>Fichier ouvert sur un poste : <see cref="Pc"/> = repère anonyme du poste (null : marque d'un agent antérieur à 0.32.0).</summary>
public sealed record OpenMark(Guid FileId, string Sid, DateTimeOffset At, string? Pc = null);

/// <summary>Type d'événement du journal d'activité.</summary>
public enum ActivityKind { Created, Modified, Moved, Deleted, Restored, VersionRestored, FolderCreated, FolderMoved, FolderDeleted, Opened }

/// <summary>Un événement du journal d'activité, signé par son auteur.</summary>
public sealed record ActivityEntry(DateTimeOffset At, string Sid, ActivityKind Kind, Guid ItemId, string Path, string? From = null, string? Detail = null)
{
    public string Describe() => Kind switch
    {
        ActivityKind.Created => T($"a créé « {Path} »", $"created \"{Path}\""),
        ActivityKind.Modified => T($"a modifié « {Path} »", $"modified \"{Path}\""),
        ActivityKind.Moved => T($"a déplacé « {From} » vers « {Path} »", $"moved \"{From}\" to \"{Path}\""),
        ActivityKind.Deleted => T($"a supprimé « {Path} » (corbeille)", $"deleted \"{Path}\" (recycle bin)"),
        ActivityKind.Restored => T($"a restauré « {Path} » depuis la corbeille", $"restored \"{Path}\" from the recycle bin"),
        ActivityKind.VersionRestored => T($"a remis une version précédente de « {Path} »", $"restored a previous version of \"{Path}\""),
        ActivityKind.FolderCreated => T($"a créé le sous-dossier « {Path} »", $"created the subfolder \"{Path}\""),
        ActivityKind.FolderMoved => T($"a renommé ou déplacé le sous-dossier « {From} » en « {Path} »", $"renamed or moved the subfolder \"{From}\" to \"{Path}\""),
        ActivityKind.FolderDeleted => T($"a supprimé le sous-dossier « {Path} » (corbeille)", $"deleted the subfolder \"{Path}\" (recycle bin)"),
        ActivityKind.Opened => T($"a ouvert « {Path} »", $"opened \"{Path}\""),
        _ => T($"{Kind} « {Path} »", $"{Kind} \"{Path}\""),
    };
}

public sealed class RemoteChangedException(string message) : IOException(message);

/// <summary>Chemins relatifs d'un dossier Algosafe : séparateur « / », comparaison sans casse (comme Windows).</summary>
public static class FolderPaths
{
    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    public static string Leaf(string path) { int i = path.LastIndexOf('/'); return i < 0 ? path : path[(i + 1)..]; }
    public static string Parent(string path) { int i = path.LastIndexOf('/'); return i < 0 ? "" : path[..i]; }
    public static string Combine(string parent, string leaf) => parent.Length == 0 ? leaf : parent + "/" + leaf;
    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    /// <summary><paramref name="path"/> est-il <paramref name="dir"/> ou à l'intérieur ?</summary>
    public static bool IsUnder(string path, string dir) =>
        dir.Length == 0 || Same(path, dir) || path.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase);
    public static int Depth(string path) => path.Length == 0 ? 0 : path.Count(c => c == '/') + 1;

    /// <summary>
    /// Refuse un nom que Windows ne permet pas de créer. Le nom vient de l'en-tête d'un fichier du partage, que tout membre
    /// peut fabriquer : « C:x » ferait sortir le chemin du dossier local, « a:b » viserait un flux NTFS caché, « NUL » ou
    /// « nom. » donneraient un fichier inaccessible.
    /// </summary>
    public static void CheckLeaf(string leaf)
    {
        if (leaf.Length == 0 || leaf.Length > 255 || leaf is "." or ".." || leaf.IndexOfAny(Forbidden) >= 0 || leaf.Any(char.IsControl)
            || leaf.EndsWith('.') || leaf.EndsWith(' ') || IsDeviceName(leaf))
            throw new ArgumentException(T($"Nom invalide : « {leaf} ».", $"Invalid name: \"{leaf}\"."));
    }

    private static readonly char[] Forbidden = ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    private static bool IsDeviceName(string leaf)
    {
        var stem = leaf.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] is >= '0' and <= '9' or '¹' or '²' or '³');
    }
}

/// <summary>
/// Un dossier Algosafe ouvert : lecture et écriture de ses fichiers chiffrés sur le partage.
/// Les sous-dossiers sont des répertoires &lt;UUID&gt; contenant un fichier <see cref="DirectoryMetaFile"/>
/// (nom réel chiffré et signé, même format que les fichiers, sans contenu). Ils reprennent la liste d'accès
/// du dossier. Les versions remplacées et les fichiers supprimés sont conservés dans <c>.algosafe\versions</c>
/// et <c>.algosafe\corbeille</c> (gérés par le client, le serveur n'a rien à installer).
/// </summary>
public sealed class SecureFolder : IDisposable
{
    /// <summary>Versions précédentes toujours gardées, quel que soit leur âge.</summary>
    public const int KeptVersions = 10;
    /// <summary>Au-delà des 10 dernières : toutes celles des dernières 24 h (au plus <see cref="MaxRecentVersions"/>),
    /// puis une par jour pendant 30 jours, puis une par semaine jusqu'à 6 mois.</summary>
    public const int MaxRecentVersions = 50;
    public static readonly TimeSpan VersionDailyUntil = TimeSpan.FromDays(30), VersionWeeklyUntil = TimeSpan.FromDays(183);
    public const string DirectoryMetaFile = ".algosafe-dossier";
    private readonly FolderKeyRing _ring;
    private readonly SigningKey? _me;
    private readonly object _indexGate = new();
    private Dictionary<Guid, string> _files = [];
    private Dictionary<Guid, RemoteDirectory> _dirs = [];
    private bool _scanned;
    private HashSet<Guid> _unreadable = [];

    /// <summary>
    /// Fichiers et sous-dossiers présents mais refusés au dernier parcours (signature d'une personne sans droit d'écriture,
    /// fichier altéré…). Ils ne doivent pas être pris pour des suppressions : la version précédente est conservée.
    /// </summary>
    public IReadOnlyCollection<Guid> Unreadable { get { lock (_indexGate) return _unreadable; } }

    private HashSet<Guid> _busy = [];

    /// <summary>
    /// Parmi <see cref="Unreadable"/> : éléments seulement tenus par un autre programme pendant le parcours (antivirus ou
    /// sauvegarde du serveur). Rien de suspect : ils seront relus au passage suivant.
    /// </summary>
    public IReadOnlyCollection<Guid> Busy { get { lock (_indexGate) return _busy; } }

    /// <summary>Violation de partage ou de verrou (sous Windows ; EWOULDBLOCK ailleurs).</summary>
    private static bool IsHeldElsewhere(IOException ex) =>
        OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 32 or 33 : ex.HResult == 11;

    /// <param name="me">Clé de signature de l'utilisateur ; null pour une lecture seule (clé de récupération…).</param>
    public SecureFolder(string path, FolderJournal journal, FolderKeyRing ring, SigningKey? me, string mySid)
    {
        Path = path; Journal = journal; _ring = ring; _me = me; MySid = mySid;
    }

    public string Path { get; }
    public FolderJournal Journal { get; }
    public string MySid { get; }

    /// <summary>Repère anonyme de ce poste dans les marques « ouvert » (voir <see cref="WorkstationTag"/>).</summary>
    public string Pc { get; set; } = WorkstationTag.Current;

    /// <summary>
    /// Versions déjà connues de ce poste (identifiant, étiquette de version), d'après son état de synchronisation : une
    /// version vue avant un retrait reste lisible même si son auteur n'a plus accès (voir <see cref="CheckAuthorStillAllowed"/>).
    /// Null : aucune version connue (outil en ligne de commande, première synchronisation).
    /// </summary>
    public Func<Guid, string, bool>? IsKnownVersion { get; set; }

    /// <summary>
    /// Dernier numéro de version accepté par ce poste pour un fichier (null : inconnu). Une version plus ancienne remise
    /// sur le partage (copiée depuis <c>.algosafe\versions</c> ou une sauvegarde) est refusée à l'ouverture : elle est
    /// valide et signée, mais la remettre ferait revenir un ancien contenu sans que personne le voie (audit, M5).
    /// </summary>
    public Func<Guid, long?>? KnownRevision { get; set; }

    /// <summary>Numéro de la prochaine version d'un fichier : au-delà de celle du partage et de celle connue du poste.</summary>
    private long NextRevision(Guid fileId, string? existingSec)
    {
        long current = 0;
        if (existingSec is not null)
            try
            {
                using var s = new FileStream(existingSec, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                current = EncryptedFile.ReadInfo(s, _ring.ForVersion).Metadata.Revision ?? 0;
            }
            catch (Exception ex) when (IsReadError(ex)) { } // illisible : la vérification du remplacement tranchera
        return Math.Max(current, Known(fileId) ?? 0) + 1;
    }

    private long? Known(Guid fileId)
    {
        try { return KnownRevision?.Invoke(fileId); }
        catch (InvalidOperationException) { return null; } // état modifié pendant la lecture
    }

    /// <exception cref="InvalidDataException">Version plus ancienne que la dernière acceptée par ce poste.</exception>
    public void CheckNotReplayed(FileInfoSec info)
    {
        if (Known(info.FileId) is { } known && (info.Metadata.Revision ?? 0) < known)
            throw new InvalidDataException(T($"version plus ancienne que celle déjà reçue par ce poste (n° {info.Metadata.Revision ?? 0} au lieu de {known} ou plus) : remise sur le partage hors d'Algosafe, refusée",
                $"older version than the one this PC already received (no. {info.Metadata.Revision ?? 0} instead of {known} or more): put back on the share outside Algosafe, refused"));
    }

    /// <summary>
    /// Un ancien membre garde les anciennes versions de la clé de dossier, et un rédacteur devenu lecteur la clé de son
    /// époque : avec elles, il pourrait encore déposer des fichiers que sa signature d'alors ferait accepter. Une version
    /// chiffrée avec une clé plus ancienne que la clé actuelle n'est donc déchiffrée que si son auteur a toujours le droit
    /// d'écrire, ou si ce poste la connaissait déjà. Les autres sont rechiffrées par l'agent d'un administrateur qui les
    /// connaissait (<see cref="ReencryptOldFiles"/>) ; jusque-là elles sont refusées à l'ouverture. Le moteur de
    /// synchronisation fait le même tri pour la liste (SyncEngine.StaleWriter) ; ici, ce sont l'ouverture d'un fichier
    /// (qui lit ce qui est sur le partage à cet instant), le rechiffrement, le renommage et la restauration.
    /// </summary>
    /// <exception cref="InvalidDataException">Version écrite avec une ancienne clé par quelqu'un qui n'a plus le droit d'écrire.</exception>
    public void CheckAuthorStillAllowed(FileInfoSec info, string tag)
    {
        if (info.FolderKeyVersion >= Journal.Current.KeyVersion) return;
        var author = Journal.Current.Members.FirstOrDefault(m => m.Fingerprint.AsSpan().SequenceEqual(info.AuthorFingerprint));
        if (author is not null && author.Role.CanWrite()) return;
        bool known;
        try { known = IsKnownVersion?.Invoke(info.FileId, tag) == true; }
        catch (InvalidOperationException) { known = false; } // état modifié pendant la lecture : on refuse, un prochain passage tranchera
        if (known) return;
        throw new InvalidDataException(T("écrit avec une ancienne clé par une personne qui n'a plus le droit d'écrire dans ce dossier : refusé",
                                         "written with an old key by someone who is no longer allowed to write in this folder: refused"));
    }
    public bool CanWrite => _me is not null && Journal.Current.Member(MySid)?.Role.CanWrite() == true && AccessEnd is null && WriteBlocked is null;

    /// <summary>
    /// Raison pour laquelle ce poste ne peut écrire dans aucun dossier (nombre de postes de la licence atteint), ou null.
    /// Réglé par l'agent ou l'application ; le poste se comporte alors comme un lecteur.
    /// </summary>
    public static string? WriteBlocked { get; set; }

    /// <summary>Date de fin de mon accès temporaire si elle est passée (null sinon).</summary>
    public DateTimeOffset? AccessEnd => Journal.Current.Member(MySid)?.Expires is { } end && end <= DateTimeOffset.UtcNow ? end : null;

    /// <exception cref="AccessEndedException">Mon accès temporaire est terminé : plus rien n'est déchiffré sur ce poste.</exception>
    public void RequireAccess()
    {
        if (AccessEnd is { } end) throw new AccessEndedException(end);
    }

    /// <summary>Ouvre un dossier avec l'identité du compte courant (DPAPI-NG en production).</summary>
    /// <param name="services">Versions de la liste des services, pour vérifier les changements de clés de récupération.</param>
    public static SecureFolder Open(string path, IMemberKeyProtector protector, IdentityStore identities, PinStore? pins = null,
        Func<long, Services.ServiceListRecord?>? services = null, Action<int>? journalRepaired = null)
    {
        var journal = LoadJournal(path, pins, services, repaired: journalRepaired);
        var ring = FolderKeys.Unlock(journal.Current, protector);
        var me = identities.OpenOwn(protector);
        return new SecureFolder(path, journal, ring, me, protector.CurrentUserSid);
    }

    /// <summary>Un fichier déposé en clair sur le partage, sans passer par Algosafe.</summary>
    public sealed record PlainFile(string PhysicalPath, string LogicalPath, long Length);

    /// <summary>
    /// Fichiers du dossier lus une seule fois, pour chiffrer une série de fichiers en clair sans reparcourir tout le
    /// partage à chaque fichier (des milliers de répertoires sur un serveur : plusieurs secondes par parcours).
    /// Tenue à jour par <see cref="EncryptPlainFile"/>.
    /// </summary>
    public sealed class PlainBatch
    {
        private readonly Dictionary<string, RemoteEntry> _byName = new(StringComparer.OrdinalIgnoreCase);

        public PlainBatch(IEnumerable<RemoteEntry> entries)
        {
            foreach (var e in entries) _byName.TryAdd(e.Name, e);
        }

        internal RemoteEntry? Find(string name) => _byName.GetValueOrDefault(name);
        internal bool Contains(string name) => _byName.ContainsKey(name);
        internal void Add(RemoteEntry e) => _byName[e.Name] = e;
        internal void Remove(RemoteEntry e) { if (_byName.TryGetValue(e.Name, out var x) && x.FileId == e.FileId) _byName.Remove(e.Name); }
    }

    /// <summary>Prépare une série de <see cref="EncryptPlainFile"/> (un seul parcours du partage).</summary>
    public PlainBatch StartPlainBatch() => new(List());

    /// <summary>Raccourci de dossier posé à la racine du partage par l'option « dossier du partage transparent ».</summary>
    public const string FolderShortcutFile = "target.lnk";

    private static readonly HashSet<string> ShellNoise = new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "thumbs.db", ".ds_store" };

    /// <summary>
    /// Fichiers en clair dans le dossier du partage (déposés directement, par exemple par l'Explorateur sur le serveur) :
    /// ils sont lisibles par quiconque a les droits du serveur. <see cref="EncryptPlainFile"/> les chiffre et les retire.
    /// </summary>
    /// <param name="unreadable">
    /// Reçoit les sous-dossiers en clair dont le contenu ne peut pas être listé (chemins logiques), alors sautés ; sans
    /// cette liste, un sous-dossier illisible lève une exception.
    /// </param>
    public List<PlainFile> FindPlainFiles(List<string>? unreadable = null)
    {
        var found = new List<PlainFile>();
        var (dirs, _) = Scan();
        var roots = new List<(string Phys, string Logical)> { (Path, "") };
        roots.AddRange(dirs.Select(d => (d.PhysicalPath, d.Path)));
        foreach (var (phys, logical) in roots) Collect(phys, logical, encryptedDir: true, found, unreadable);
        return found;
    }

    private static void Collect(string phys, string logical, bool encryptedDir, List<PlainFile> found, List<string>? unreadable)
    {
        if (!Directory.Exists(phys)) return;
        string[] files, subs;
        try { (files, subs) = (Directory.GetFiles(phys), Directory.GetDirectories(phys)); }
        catch (UnauthorizedAccessException) when (unreadable is not null && logical.Length > 0) { unreadable.Add(logical); return; }
        foreach (var f in files)
        {
            var name = System.IO.Path.GetFileName(f);
            if (encryptedDir && (name.EndsWith(".sec", StringComparison.OrdinalIgnoreCase) || name == DirectoryMetaFile)) continue;
            if (ShellNoise.Contains(name)) continue;
            // Raccourci du dossier « transparent » posé par l'agent à la racine (voir l'agent, ShareRedirect).
            if (logical.Length == 0 && name.Equals(FolderShortcutFile, StringComparison.OrdinalIgnoreCase)) continue;
            // Avis « Fichiers chiffrés par Algosafe » posé par l'agent à la racine (voir ShareView).
            if (logical.Length == 0 && encryptedDir && ShareView.IsNotice(name)) continue;
            found.Add(new PlainFile(f, FolderPaths.Combine(logical, name), new FileInfo(f).Length));
        }
        foreach (var sub in subs)
        {
            var name = System.IO.Path.GetFileName(sub);
            if (encryptedDir && (Guid.TryParse(name, out _) || name == FolderJournal.MetaDirectory)) continue; // parcourus à part, ou métadonnées
            if (logical.Length == 0 && name.Equals(FolderDecryption.ArchiveDirectory, StringComparison.OrdinalIgnoreCase)) continue; // reste d'un ancien retrait du chiffrement
            // Annuaire, liste des services, parc, fiches de présence : déposés par les agents à côté d'un autre dossier Algosafe
            // rangé ici. Rien de secret, et ils doivent rester lisibles sur le partage : ce ne sont pas des fichiers en clair.
            if (TechnicalFolders.IsTechnical(name)) continue;
            // Autre dossier Algosafe rangé ici (relié à part, avec sa propre liste d'accès) : ses fichiers sont déjà chiffrés,
            // et les déplacer dans ce dossier-ci le rendrait injoignable.
            if (FolderJournal.Exists(sub)) continue;
            Collect(sub, FolderPaths.Combine(logical, name), encryptedDir: false, found, unreadable);
        }
    }

    /// <summary>Chiffre un fichier déposé en clair à son emplacement logique, puis efface la copie en clair du partage.</summary>
    /// <remarks>
    /// Tout ou rien : si l'original ne peut pas être effacé du partage (droits du serveur, fichier ouvert ailleurs), la
    /// copie chiffrée qui vient d'être écrite est retirée et le fichier reste en clair, sans doublon. Un original en
    /// lecture seule perd cet attribut juste avant d'être effacé. Une copie chiffrée identique laissée par un passage
    /// interrompu (même nom, même contenu) est reprise telle quelle au lieu d'une copie « (déposé en clair 2) ».
    /// </remarks>
    /// <param name="progress">
    /// Reçoit chaque bloc traité : le fichier est lu une fois pour son empreinte, une fois pour le chiffrer, puis relu
    /// déchiffré pour vérification, soit trois fois sa longueur en tout (<see cref="EncryptPasses"/>).
    /// </param>
    /// <param name="batch">Série en cours (<see cref="StartPlainBatch"/>) ; sans elle, tout le partage est parcouru.</param>
    public RemoteEntry EncryptPlainFile(PlainFile plain, Action<long>? progress = null, PlainBatch? batch = null)
    {
        var parent = "";
        foreach (var part in FolderPaths.Parent(plain.LogicalPath).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            parent = FolderPaths.Combine(parent, part);
            if (FindDirectory(parent) is null) CreateDirectory(parent);
        }
        var existing = batch is not null ? batch.Find(plain.LogicalPath) : List().FirstOrDefault(e => FolderPaths.Same(e.Name, plain.LogicalPath));
        RemoteEntry entry;
        bool reused = false;
        void Undo() { if (reused) return; Delete(entry.FileId); batch?.Remove(entry); }
        var info = new FileInfo(plain.PhysicalPath);
        var (length, written) = (info.Length, info.LastWriteTimeUtc);
        // « Lecture seule », « caché », « système » : notés avec le fichier, pour être remis sur chaque poste.
        FileMarks? marks = FileMarking.From(info.Attributes) is var m && m != FileMarks.None ? m : null;
        // Personne ne peut écrire dans le fichier pendant qu'il est lu, haché, chiffré puis vérifié ; un fichier ouvert
        // en écriture ailleurs (un tableur ouvert) échoue ici et reste en place, pour un prochain passage.
        using (var input = new FileStream(plain.PhysicalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Stream source = progress is null ? input : new ProgressReadStream(input, progress);
            var expected = System.Security.Cryptography.SHA256.HashData(source);
            input.Position = 0;
            if (existing is not null && existing.Length == length && SameContent(existing.FileId, expected, progress))
            {
                // Déjà chiffré par un passage interrompu avant l'effacement de l'original : rien à réécrire.
                entry = existing;
                reused = true;
            }
            else
            {
                entry = Write(existing is null ? plain.LogicalPath : ConflictFree(plain.LogicalPath, batch), source, written, marks: marks);
                batch?.Add(entry);
                // Relu et déchiffré avant d'effacer l'original : la copie en clair ne disparaît qu'une fois la copie chiffrée prouvée.
                if (!SameContent(entry.FileId, expected, progress))
                {
                    Undo();
                    throw new InvalidDataException(T($"La copie chiffrée de {plain.LogicalPath} ne correspond pas à l'original : l'original est gardé.",
                                                     $"The encrypted copy of {plain.LogicalPath} does not match the original: the original is kept."));
                }
            }
        }
        info.Refresh();
        if (info.Length != length || info.LastWriteTimeUtc != written)
        {
            Undo();
            throw new IOException(T($"{plain.LogicalPath} a changé pendant son chiffrement : l'original est gardé, il sera repris au prochain passage.",
                                    $"{plain.LogicalPath} changed while it was being encrypted: the original is kept and will be taken again next time."));
        }
        try { DeletePlain(plain.PhysicalPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sans cela, le fichier existerait deux fois (chiffré et en clair) et le passage suivant en ferait un doublon.
            Undo();
            throw new IOException(T($"Le partage refuse d'effacer l'original de {plain.LogicalPath} (droits du serveur, ou fichier ouvert par quelqu'un) : il reste en clair, sans copie chiffrée en double. ({ex.Message})",
                                    $"The share refuses to delete the original of {plain.LogicalPath} (server rights, or file open by someone): it stays unencrypted, with no duplicate encrypted copy. ({ex.Message})"), ex);
        }
        // Répertoire en clair devenu vide : retiré aussi.
        var dir = System.IO.Path.GetDirectoryName(plain.PhysicalPath)!;
        while (!string.Equals(dir.TrimEnd(System.IO.Path.DirectorySeparatorChar), Path.TrimEnd(System.IO.Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
               && !Guid.TryParse(System.IO.Path.GetFileName(dir), out _) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            try { Directory.Delete(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { break; } // le fichier est chiffré : un répertoire vide qui reste n'est pas une erreur
            dir = System.IO.Path.GetDirectoryName(dir)!;
        }
        return entry;
    }

    /// <summary>Le contenu déchiffré de <paramref name="fileId"/> a-t-il l'empreinte <paramref name="expected"/> ?</summary>
    private bool SameContent(Guid fileId, byte[] expected, Action<long>? progress)
    {
        using var check = new HashingSink();
        try { DecryptTo(fileId, progress is null ? check : new ProgressWriteStream(check, progress)); }
        catch (Exception ex) when (IsReadError(ex)) { return false; }
        return check.Hash().AsSpan().SequenceEqual(expected);
    }

    /// <summary>Efface l'original en clair, même marqué en lecture seule (attribut remis si l'effacement échoue).</summary>
    private static void DeletePlain(string path)
    {
        var attributes = File.GetAttributes(path);
        var blocking = attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
        if (blocking != 0) File.SetAttributes(path, attributes & ~blocking);
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (blocking != 0) try { File.SetAttributes(path, attributes); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Nombre de passages sur le contenu d'un fichier chiffré par <see cref="EncryptPlainFile"/> (empreinte, chiffrement, vérification).</summary>
    public const int EncryptPasses = 3;

    private string ConflictFree(string path, PlainBatch? batch = null)
    {
        var parent = FolderPaths.Parent(path);
        var stem = System.IO.Path.GetFileNameWithoutExtension(FolderPaths.Leaf(path));
        var ext = System.IO.Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var candidate = FolderPaths.Combine(parent, $"{stem} (déposé en clair {i}){ext}");
            if (batch is not null ? !batch.Contains(candidate) : !List().Any(e => FolderPaths.Same(e.Name, candidate))) return candidate;
        }
    }

    /// <summary>Charge le journal en épinglant sa première entrée à la première ouverture.</summary>
    /// <param name="trackLatest">
    /// Refuse un journal plus court que le dernier vérifié sur ce poste (entrées supprimées sur le partage), puis retient
    /// la dernière entrée. Faux pour la copie chiffrée hors ligne, qui est sur le poste et peut être en retard sur le partage.
    /// Un journal raccourci (partage restauré depuis une sauvegarde plus ancienne) est d'abord complété avec les copies
    /// des entrées vérifiées gardées sur le poste (<see cref="ChainCopies"/>).
    /// </param>
    /// <param name="repaired">Appelé avec le nombre d'entrées remises sur le partage depuis les copies du poste.</param>
    public static FolderJournal LoadJournal(string path, PinStore? pins, Func<long, Services.ServiceListRecord?>? services = null, bool trackLatest = true,
        Action<int>? repaired = null)
    {
        if (pins is null) return FolderJournal.Load(path, null, services);
        var first = FolderJournal.Load(path, null, services);
        var pinned = pins.Get(first.Current.FolderId);
        if (pinned is null) { CheckNotTruncated(path, first); pinned = first.Entries[0].Hash(); pins.Set(first.Current.FolderId, pinned); }
        else first = FolderJournal.Load(path, pinned, services);
        if (!trackLatest) return first;
        return ChainCopies.LoadRepairing(pins, first.Current.FolderId.ToString(), FolderJournal.JournalDirectory(path), first,
            () => FolderJournal.Load(path, pinned, services), j => j.Entries.Select(e => e.Hash()).ToList(), repaired);
    }

    /// <summary>
    /// Décision d'un administrateur après une restauration du partage : remet le journal vérifié par ce poste, en mettant
    /// de côté dans <c>.algosafe\journal-ecarte\&lt;date&gt;</c> les entrées du partage qui en diffèrent. Renvoie ces entrées.
    /// </summary>
    public static IReadOnlyList<FolderKeyRecord> RestoreJournalFromThisPc(string path, Guid folderId, PinStore pins, Func<long, Services.ServiceListRecord?>? services = null)
    {
        var aside = System.IO.Path.Combine(path, FolderJournal.MetaDirectory, "journal-ecarte", DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
        var pinned = pins.Get(folderId) ?? throw new InvalidOperationException(T("Ce dossier n'est pas épinglé sur ce poste.", "This folder is not pinned on this PC."));
        var moved = ChainCopies.RestoreDiverged(pins, folderId.ToString(), FolderJournal.JournalDirectory(path), aside, () =>
        {
            var j = FolderJournal.Load(path, pinned, services);
            pins.CheckLatest(folderId.ToString(), j.Entries.Select(e => e.Hash()).ToList());
        });
        return moved.Select(f => FolderKeyRecord.FromJson(File.ReadAllBytes(f))).ToList();
    }

    // ---------- Lecture ----------

    /// <summary>
    /// Fichiers lisibles du dossier et de ses sous-dossiers. Les éléments illisibles sont listés dans
    /// <paramref name="errors"/> (un sous-dossier illisible masque tout son contenu).
    /// </summary>
    public List<RemoteEntry> List(List<string>? errors = null) => Scan(errors).Files;

    /// <summary>Sous-dossiers lisibles, parents avant enfants.</summary>
    public List<RemoteDirectory> ListDirectories(List<string>? errors = null) => Scan(errors).Dirs;

    /// <summary>Parcourt tout le dossier : sous-dossiers (parents d'abord) et fichiers.</summary>
    /// <summary>Copies en conflit d'un stockage en ligne trouvées au dernier <see cref="Scan"/> (0.26.0).</summary>
    public IReadOnlyList<string> ProviderCopies { get; private set; } = [];

    /// <summary>
    /// Range les copies en conflit d'un stockage en ligne : chacune devient la version précédente la plus récente de son
    /// fichier (rien n'est perdu, « Versions précédentes » la rend), ou prend le vrai nom si le fichier n'existe plus que
    /// sous forme de copie. Seul un membre qui peut écrire le fait. Renvoie les noms réels des fichiers concernés.
    /// </summary>
    public IReadOnlyList<string> AdoptProviderCopies()
    {
        if (!CanWrite || ProviderCopies.Count == 0) return [];
        var done = new List<string>();
        foreach (var copy in ProviderCopies)
        {
            if (!File.Exists(copy)) continue;
            try
            {
                var (rel, parent) = DirectoryOf(copy);
                var e = Read(copy, rel, parent);
                var canonical = Locate(e.FileId);
                if (canonical is not null && File.Exists(canonical)) { ArchiveVersion(e.FileId, copy); PruneVersions(e.FileId); }
                else
                {
                    var dest = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(copy)!, $"{e.FileId}.sec");
                    File.Move(copy, dest);
                    lock (_indexGate) _files[e.FileId] = dest;
                }
                done.Add(e.Name);
            }
            catch (Exception ex) when (IsReadError(ex)) { }
        }
        ProviderCopies = [];
        return done;
    }

    public (List<RemoteDirectory> Dirs, List<RemoteEntry> Files) Scan(List<string>? errors = null)
    {
        var dirs = new List<RemoteDirectory>();
        var files = new List<RemoteEntry>();
        var fileIndex = new Dictionary<Guid, string>();
        var unreadable = new HashSet<Guid>();
        var busy = new HashSet<Guid>();
        var copies = new List<string>();
        var queue = new Queue<(string Phys, string RelPath, Guid? Id)>();
        queue.Enqueue((Path, "", null));
        while (queue.Count > 0)
        {
            var (phys, rel, parentId) = queue.Dequeue();
            foreach (var fi in new DirectoryInfo(phys).EnumerateFiles("*.sec"))
            {
                var sec = fi.FullName;
                // Copie en conflit d'un stockage en ligne (« <id> (1).sec ») : le vrai nom reste la version courante ;
                // la copie est rangée ensuite dans les versions précédentes (AdoptProviderCopies).
                if (!Guid.TryParse(System.IO.Path.GetFileNameWithoutExtension(fi.Name), out _))
                {
                    if (Algosafe.Core.Files.CloudStorage.IsProviderCopy(fi.Name, out _)) copies.Add(sec);
                    continue;
                }
                try
                {
                    var e = Read(fi, rel, parentId);
                    if (fileIndex.TryAdd(e.FileId, sec)) files.Add(e);
                    else errors?.Add(T($"{RelativeShare(sec)} : identifiant en double, ignoré", $"{RelativeShare(sec)}: duplicate identifier, ignored"));
                }
                // Un seul fichier déplacé ou tenu ailleurs ne doit pas arrêter la synchronisation de tout le dossier.
                catch (FileNotFoundException) { } // retiré pendant le parcours
                catch (IOException ex) when (IsHeldElsewhere(ex))
                {
                    if (Guid.TryParse(System.IO.Path.GetFileNameWithoutExtension(sec), out var heldId)) { unreadable.Add(heldId); busy.Add(heldId); }
                }
                catch (Exception ex) when (IsReadError(ex))
                {
                    errors?.Add($"{RelativeShare(sec)} : {ex.Message}");
                    if (Guid.TryParse(System.IO.Path.GetFileNameWithoutExtension(sec), out var badId)) unreadable.Add(badId);
                }
            }
            foreach (var sub in Directory.GetDirectories(phys))
            {
                if (!Guid.TryParse(System.IO.Path.GetFileName(sub), out var dirId)) continue; // .algosafe, etc.
                var meta = new FileInfo(System.IO.Path.Combine(sub, DirectoryMetaFile));
                if (!meta.Exists) continue;
                try
                {
                    var d = ReadDirectory(meta, rel, parentId);
                    if (d.DirId != dirId) throw new InvalidDataException(T("le nom du répertoire ne correspond pas à son identifiant", "the directory name does not match its identifier"));
                    dirs.Add(d);
                    queue.Enqueue((sub, d.Path, d.DirId));
                }
                catch (IOException ex) when (IsHeldElsewhere(ex)) { unreadable.Add(dirId); busy.Add(dirId); }
                catch (Exception ex) when (IsReadError(ex))
                {
                    errors?.Add($"{RelativeShare(sub)} (sous-dossier) : {ex.Message}");
                    unreadable.Add(dirId);
                }
            }
        }
        lock (_indexGate)
        {
            foreach (var id in _replacing.Where(id => !fileIndex.ContainsKey(id))) { unreadable.Add(id); busy.Add(id); }
            _files = fileIndex;
            _dirs = dirs.ToDictionary(d => d.DirId);
            _scanned = true;
            _unreadable = unreadable;
            _busy = busy;
        }
        ProviderCopies = copies;
        return (dirs, files);
    }

    public RemoteEntry? Find(Guid fileId)
    {
        var sec = Locate(fileId);
        if (sec is null) return null;
        var (rel, parent) = DirectoryOf(sec);
        return Read(sec, rel, parent);
    }

    /// <summary>Vérifie la signature et déchiffre vers <paramref name="output"/>.</summary>
    public RemoteEntry DecryptTo(Guid fileId, Stream output)
    {
        RequireAccess();
        var sec = Locate(fileId) ?? throw new FileNotFoundException(T("Fichier absent du partage.", "File missing from the share."));
        var (rel, parent) = DirectoryOf(sec);
        using var input = new FileStream(sec, FileMode.Open, FileAccess.Read, FileShare.Read);
        var tag = EncryptedFile.VersionTag(input);
        var keyVersion = KeyVersionOf(input);
        input.Position = 0;
        // Refus avant le moindre octet en clair livré (voir CheckAuthorStillAllowed).
        var head = EncryptedFile.ReadInfo(input, _ring.ForVersion);
        CheckAuthorStillAllowed(head, tag);
        CheckNotReplayed(head);
        input.Position = 0;
        var info = EncryptedFile.Decrypt(input, output, _ring.ForVersion, fp => Journal.WriterKey(fp, keyVersion));
        return ToEntry(info, tag, sec, rel, parent);
    }

    /// <summary>Identifiant du sous-dossier de chemin réel <paramref name="path"/> (null pour la racine).</summary>
    /// <exception cref="DirectoryNotFoundException">Ce sous-dossier n'existe pas sur le partage.</exception>
    public Guid? ResolveDirectory(string path)
    {
        if (path.Length == 0) return null;
        var d = FindDirectory(path);
        if (d is null || !Directory.Exists(d.PhysicalPath)) { Scan(); d = FindDirectory(path); }
        return d?.DirId ?? throw new DirectoryNotFoundException(T($"Sous-dossier « {path} » absent du partage.", $"Subfolder \"{path}\" missing from the share."));
    }

    // ---------- Écriture des fichiers ----------

    /// <summary>
    /// Chiffre et dépose un fichier au chemin réel <paramref name="path"/> (son sous-dossier doit exister).
    /// Avec <paramref name="fileId"/>, remplace ce fichier, où qu'il soit, à condition qu'il soit encore à la
    /// version <paramref name="expectedTag"/> (sinon <see cref="RemoteChangedException"/>).
    /// </summary>
    /// <param name="marks">Attributs Windows à noter ; null : ceux de la version remplacée sont gardés.</param>
    public RemoteEntry Write(string path, Stream content, DateTimeOffset modified, Guid? fileId = null, string? expectedTag = null, FileMarks? marks = null)
    {
        RequireWrite();
        var leaf = FolderPaths.Leaf(path);
        FolderPaths.CheckLeaf(leaf);
        var parentId = ResolveDirectory(FolderPaths.Parent(path));
        var id = fileId ?? Guid.NewGuid();
        var tmp = PendingPath(id);
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            {
                long length = content.CanSeek ? content.Length - content.Position : -1;
                if (length < 0)
                {
                    var buffer = new MemoryStream();
                    content.CopyTo(buffer);
                    buffer.Position = 0; content = buffer; length = buffer.Length;
                }
                var replaced = fileId is null ? null : Locate(id);
                var revision = NextRevision(id, replaced);
                if (replaced is not null) marks ??= MarksOf(replaced);
                EncryptedFile.Encrypt(content, output, new FileMetadata(leaf, length, modified, parentId ?? Guid.Empty, Revision: revision, Marks: marks), _ring.Current, _ring.CurrentVersion, _me!, id);
                output.Flush(flushToDisk: true); // coupure de courant : la version mise en place est vraiment écrite
            }
            return Commit(tmp, path, parentId, id, fileId is not null, expectedTag);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>
    /// Comme <see cref="Write"/>, mais le contenu vient d'un autre fichier du partage (<paramref name="sourceId"/>),
    /// rechiffré en flux sans passer par la mémoire ni par le disque en clair. La signature de la source est vérifiée :
    /// si elle est invalide, rien n'est écrit. Sert à renommer un fichier et à garder sa version après un conflit.
    /// </summary>
    /// <param name="modified">Date de modification à enregistrer ; par défaut celle de la source.</param>
    /// <param name="marks">Attributs Windows à noter ; par défaut ceux de la source.</param>
    public RemoteEntry WriteFrom(Guid sourceId, string path, Guid fileId, string? expectedTag = null, DateTimeOffset? modified = null, FileMarks? marks = null)
    {
        RequireWrite();
        var source = Locate(sourceId) ?? throw new RemoteChangedException(T("Le fichier source a été supprimé du partage entre-temps.", "The source file was deleted from the share in the meantime."));
        var from = sourceId == fileId ? Find(fileId)?.Name : null;
        return WriteFromSec(source, path, fileId, expectedTag, modified, from, marks);
    }

    /// <summary>Attributs notés dans un fichier du partage (null s'il n'est pas lisible : l'écriture en cours dira pourquoi).</summary>
    private FileMarks? MarksOf(string sec)
    {
        try
        {
            using var s = new FileStream(sec, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return EncryptedFile.ReadInfo(s, _ring.ForVersion).Metadata.Marks;
        }
        catch (Exception ex) when (IsReadError(ex)) { return null; }
    }

    private RemoteEntry WriteFromSec(string sourceSec, string path, Guid fileId, string? expectedTag, DateTimeOffset? modified, string? renamedFrom = null, FileMarks? marks = null)
    {
        var leaf = FolderPaths.Leaf(path);
        FolderPaths.CheckLeaf(leaf);
        var parentId = ResolveDirectory(FolderPaths.Parent(path));
        var revision = NextRevision(fileId, Locate(fileId));
        var tmp = Reencrypt(sourceSec, fileId, m => new FileMetadata(leaf, m.Length, modified ?? m.Modified, parentId ?? Guid.Empty, Revision: revision, Marks: marks ?? m.Marks));
        try { return Commit(tmp, path, parentId, fileId, replace: true, expectedTag, renamedFrom); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>Met en place un fichier chiffré prêt (<paramref name="tmp"/>) : contrôle de version, historique, index, journal.</summary>
    private RemoteEntry Commit(string tmp, string path, Guid? parentId, Guid id, bool replace, string? expectedTag, string? renamedFrom = null)
    {
        var leaf = FolderPaths.Leaf(path);
        var existing = replace ? Locate(id) : null;
        var sec = System.IO.Path.Combine(PhysicalDirectory(parentId), $"{id}.sec");
        string? archived = null;
        if (existing is not null)
        {
            if (expectedTag is not null && TagOf(existing) != expectedTag)
                throw new RemoteChangedException(T($"« {leaf} » a été modifié sur le partage entre-temps.", $"\"{leaf}\" was modified on the share in the meantime."));
            archived = ArchiveVersion(id, existing);
        }
        else if (expectedTag is not null)
            throw new RemoteChangedException(T($"« {leaf} » a été supprimé du partage entre-temps.", $"\"{leaf}\" was deleted from the share in the meantime."));
        // Rien entre le rangement de l'ancienne version et la mise en place de la nouvelle : le fichier n'est absent du
        // partage qu'un instant. Si la seconde échoue, l'ancienne version reprend sa place. Poste éteint juste entre les
        // deux : un autre passage termine le remplacement (voir FinishInterruptedWrites).
        try { File.Move(tmp, sec, overwrite: true); }
        catch when (archived is not null)
        {
            try { if (!File.Exists(existing!)) File.Move(archived, existing!); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // reste dans l'historique
            throw;
        }
        lock (_indexGate) _files[id] = sec;
        if (archived is not null) PruneVersions(id);
        if (renamedFrom is not null && existing is not null && !FolderPaths.Same(renamedFrom, path)) Activity(ActivityKind.Moved, id, path, renamedFrom);
        else Activity(existing is null ? ActivityKind.Created : ActivityKind.Modified, id, path);
        return Read(sec, FolderPaths.Parent(path), parentId);
    }

    /// <summary>Fichier chiffré en préparation : son nom porte l'identifiant du fichier qu'il va remplacer.</summary>
    private string PendingPath(Guid id) => System.IO.Path.Combine(MetaDir("tmp"), $"{id}.{Guid.NewGuid():N}.tmp");

    /// <summary>
    /// Âge à partir duquel un remplacement inachevé est terminé par un autre passage : entre le rangement de l'ancienne
    /// version et la mise en place de la nouvelle, il ne s'écoule normalement que quelques millisecondes.
    /// </summary>
    public static readonly TimeSpan InterruptedWriteAge = TimeSpan.FromSeconds(30);

    private HashSet<Guid> _replacing = [];

    /// <summary>À appeler au début d'un passage : les remplacements inachevés seront recherchés de nouveau.</summary>
    internal void ForgetInterruptedWrites() { lock (_indexGate) _replacing = []; }

    /// <summary>
    /// Termine les remplacements interrompus (poste éteint ou agent arrêté) entre le rangement de l'ancienne version et la
    /// mise en place de la nouvelle : le fichier n'était plus que dans les versions précédentes. La nouvelle version,
    /// complète dans <c>.algosafe/tmp</c>, est vérifiée puis mise à sa place. Trop récente, ou sans droit d'écriture ici, le
    /// fichier est noté comme occupé (<see cref="Busy"/>) : il ne doit pas être pris pour supprimé.
    /// </summary>
    /// <param name="missing">Fichiers connus, absents du partage et de la corbeille.</param>
    /// <returns>Le nombre de fichiers remis en place.</returns>
    public int FinishInterruptedWrites(IReadOnlyCollection<Guid> missing, DateTimeOffset? now = null)
    {
        var dir = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "tmp");
        var replacing = new HashSet<Guid>();
        int done = 0;
        if (missing.Count > 0 && Directory.Exists(dir))
        {
            var pending = new DirectoryInfo(dir).GetFiles("*.tmp")
                .Select(f => (File: f, Id: f.Name.Length > 37 && f.Name[36] == '.' && Guid.TryParse(f.Name.AsSpan(0, 36), out var id) ? id : Guid.Empty))
                .Where(p => p.Id != Guid.Empty && missing.Contains(p.Id))
                .OrderByDescending(p => p.File.LastWriteTimeUtc);
            var limit = ((now ?? DateTimeOffset.UtcNow) - InterruptedWriteAge).UtcDateTime;
            var finished = new HashSet<Guid>();
            foreach (var (file, id) in pending)
            {
                if (finished.Contains(id)) continue;
                // Sans version rangée, ce n'est pas un remplacement commencé.
                var versions = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "versions", id.ToString());
                if (!Directory.Exists(versions) || !Directory.EnumerateFiles(versions, "*.sec").Any()) continue;
                try
                {
                    if (CompletedTarget(file.FullName, id) is not { } target) continue;
                    if (!CanWrite || WriteBlocked is not null || file.LastWriteTimeUtc > limit) { replacing.Add(id); continue; }
                    File.Move(file.FullName, target); // déjà terminé par un autre poste : refusé, rien n'est écrasé
                    lock (_indexGate) _files[id] = target;
                    replacing.Remove(id);
                    finished.Add(id);
                    done++;
                }
                catch (FileNotFoundException) { } // terminé entre-temps
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { replacing.Add(id); } // encore tenu
            }
        }
        lock (_indexGate)
        {
            _replacing = replacing;
            _unreadable.UnionWith(replacing);
            _busy.UnionWith(replacing);
        }
        return done;
    }

    /// <summary>
    /// Emplacement prévu d'une version en préparation, si elle est complète et acceptable (contenu et signature vérifiés) ;
    /// null sinon (écriture interrompue avant la fin, sous-dossier supprimé).
    /// </summary>
    private string? CompletedTarget(string tmp, Guid id)
    {
        try
        {
            using var s = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read);
            var tag = EncryptedFile.VersionTag(s);
            var keyVersion = KeyVersionOf(s);
            s.Position = 0;
            var info = EncryptedFile.Decrypt(s, Stream.Null, _ring.ForVersion, fp => Journal.WriterKey(fp, keyVersion));
            if (info.FileId != id) return null;
            CheckAuthorStillAllowed(info, tag);
            CheckNotReplayed(info);
            Guid? parent = info.Metadata.Location is { } l && l != Guid.Empty ? l : null;
            if (parent is { } p && DirectoryById(p) is null) return null;
            return System.IO.Path.Combine(PhysicalDirectory(parent), $"{id}.sec");
        }
        catch (Exception ex) when (ex is not IOException && IsReadError(ex)) { return null; }
        catch (EndOfStreamException) { return null; }
    }

    /// <summary>
    /// Déplace un fichier vers un autre sous-dossier (même nom réel, même contenu). Son emplacement étant signé dans
    /// l'en-tête, le fichier est rechiffré et resigné pour son nouveau sous-dossier, sans créer de version précédente.
    /// Pour changer de nom, utiliser <see cref="Write"/> (le nom est chiffré dans l'en-tête).
    /// </summary>
    public RemoteEntry Move(Guid fileId, string newPath, string? expectedTag = null)
    {
        RequireWrite();
        var sec = Locate(fileId) ?? throw new RemoteChangedException(T("Le fichier a été supprimé du partage entre-temps.", "The file was deleted from the share in the meantime."));
        if (expectedTag is not null && TagOf(sec) != expectedTag)
            throw new RemoteChangedException(T("Le fichier a été modifié sur le partage entre-temps.", "The file was modified on the share in the meantime."));
        var (rel, parent) = DirectoryOf(sec);
        if (!string.Equals(Read(sec, rel, parent).Leaf, FolderPaths.Leaf(newPath), StringComparison.Ordinal))
            throw new InvalidOperationException(T("Move ne change pas le nom d'un fichier : utilisez Write.", "Move does not change a file's name: use Write."));
        var parentId = ResolveDirectory(FolderPaths.Parent(newPath));
        var dest = System.IO.Path.Combine(PhysicalDirectory(parentId), $"{fileId}.sec");
        if (!string.Equals(dest, sec, StringComparison.OrdinalIgnoreCase))
        {
            var tmp = Reencrypt(sec, fileId, m => m with { Location = parentId ?? Guid.Empty });
            try
            {
                File.Move(tmp, dest);
                try { File.Delete(sec); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Fichier ouvert par quelqu'un : sans cela, il serait à deux endroits à la fois avec le même identifiant.
                    try { File.Delete(dest); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    throw;
                }
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        lock (_indexGate) _files[fileId] = dest;
        if (!string.Equals(dest, sec, StringComparison.OrdinalIgnoreCase)) Activity(ActivityKind.Moved, fileId, newPath, FolderPaths.Combine(rel, FolderPaths.Leaf(newPath)));
        return Read(dest, FolderPaths.Parent(newPath), parentId);
    }

    /// <summary>
    /// Identifiants des fichiers et sous-dossiers passés par la corbeille du dossier (suppression faite par Algosafe),
    /// y compris ceux rangés dans un sous-dossier supprimé.
    /// </summary>
    public HashSet<Guid> TrashedIds()
    {
        var ids = new HashSet<Guid>();
        var trash = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "corbeille");
        if (!Directory.Exists(trash)) return ids;
        foreach (var entry in Directory.EnumerateFileSystemEntries(trash, "*", SearchOption.AllDirectories))
        {
            var name = System.IO.Path.GetFileName(entry);
            if (name.Length >= 36 && Guid.TryParse(name.AsSpan(0, 36), out var id)) ids.Add(id);
        }
        return ids;
    }

    /// <summary>Déplace un fichier vers la corbeille du dossier (si encore à la version attendue).</summary>
    public void Delete(Guid fileId, string? expectedTag = null)
    {
        RequireWrite();
        var sec = Locate(fileId);
        if (sec is null) return;
        if (expectedTag is not null && TagOf(sec) != expectedTag)
            throw new RemoteChangedException(T("Le fichier a été modifié sur le partage entre-temps.", "The file was modified on the share in the meantime."));
        var (rel, parent) = DirectoryOf(sec);
        string? name = null;
        try { name = Read(sec, rel, parent).Name; } catch (Exception ex) when (IsReadError(ex)) { }
        var trashed = System.IO.Path.Combine(MetaDir("corbeille"), $"{fileId}-{DateTime.UtcNow:yyyyMMddHHmmssfff}.sec");
        File.Move(sec, trashed);
        WriteOrigin(trashed, parent);
        lock (_indexGate) _files.Remove(fileId);
        Activity(ActivityKind.Deleted, fileId, name ?? fileId.ToString());
    }

    // ---------- Sous-dossiers ----------

    /// <summary>Crée le sous-dossier <paramref name="path"/> (son parent doit exister). Renvoie l'existant s'il y en a un.</summary>
    public RemoteDirectory CreateDirectory(string path)
    {
        RequireWrite();
        if (!_scanned) Scan(); // dossier ouvert sans avoir été lu : l'existant n'est pas encore connu
        var existing = FindDirectory(path);
        if (existing is not null) return existing;
        var leaf = FolderPaths.Leaf(path);
        FolderPaths.CheckLeaf(leaf);
        var parentPath = FolderPaths.Parent(path);
        var parentId = ResolveDirectory(parentPath);
        var id = Guid.NewGuid();
        var phys = System.IO.Path.Combine(PhysicalDirectory(parentId), id.ToString());
        Directory.CreateDirectory(phys);
        WriteDirectoryMeta(phys, id, leaf, parentId);
        var d = ReadDirectory(System.IO.Path.Combine(phys, DirectoryMetaFile), parentPath, parentId);
        lock (_indexGate) _dirs[id] = d;
        Activity(ActivityKind.FolderCreated, id, path);
        return d;
    }

    /// <summary>
    /// Renomme ou déplace un sous-dossier (avec tout son contenu, sans rien rechiffrer d'autre que son nom),
    /// à condition qu'il soit encore à la version <paramref name="expectedTag"/>.
    /// </summary>
    public RemoteDirectory MoveDirectory(Guid dirId, string newPath, string? expectedTag = null)
    {
        RequireWrite();
        var d = DirectoryById(dirId) ?? throw new RemoteChangedException(T("Le sous-dossier a été supprimé du partage entre-temps.", "The subfolder was deleted from the share in the meantime."));
        var meta = System.IO.Path.Combine(d.PhysicalPath, DirectoryMetaFile);
        if (expectedTag is not null && TagOf(meta) != expectedTag)
            throw new RemoteChangedException(T($"Le sous-dossier « {d.Leaf} » a été renommé ou déplacé sur le partage entre-temps.", $"The subfolder \"{d.Leaf}\" was renamed or moved on the share in the meantime."));
        var newParentPath = FolderPaths.Parent(newPath);
        if (FolderPaths.IsUnder(newParentPath, d.Path)) throw new ArgumentException(T("Un dossier ne peut pas être déplacé dans lui-même.", "A folder cannot be moved into itself."));
        var newParentId = ResolveDirectory(newParentPath);
        var phys = d.PhysicalPath;
        if (newParentId != d.ParentId)
        {
            var dest = System.IO.Path.Combine(PhysicalDirectory(newParentId), dirId.ToString());
            Directory.Move(phys, dest);
            phys = dest;
        }
        // L'emplacement du sous-dossier est signé avec son nom : un nouveau parent demande aussi de le réécrire.
        if (newParentId != d.ParentId || !string.Equals(d.Leaf, FolderPaths.Leaf(newPath), StringComparison.Ordinal))
        {
            FolderPaths.CheckLeaf(FolderPaths.Leaf(newPath));
            WriteDirectoryMeta(phys, dirId, FolderPaths.Leaf(newPath), newParentId);
        }
        Scan(); // les chemins de tout le contenu ont changé
        Activity(ActivityKind.FolderMoved, dirId, newPath, d.Path);
        return DirectoryById(dirId)!;
    }

    /// <summary>Met un sous-dossier et tout son contenu dans la corbeille du dossier.</summary>
    public void DeleteDirectory(Guid dirId, string? expectedTag = null)
    {
        RequireWrite();
        var d = DirectoryById(dirId);
        if (d is null) return;
        if (expectedTag is not null && TagOf(System.IO.Path.Combine(d.PhysicalPath, DirectoryMetaFile)) != expectedTag)
            throw new RemoteChangedException(T($"Le sous-dossier « {d.Leaf} » a été modifié sur le partage entre-temps.", $"The subfolder \"{d.Leaf}\" was modified on the share in the meantime."));
        var trashed = System.IO.Path.Combine(MetaDir("corbeille"), $"{dirId}-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
        Directory.Move(d.PhysicalPath, trashed);
        WriteOrigin(trashed, d.ParentId);
        Scan();
        Activity(ActivityKind.FolderDeleted, dirId, d.Path);
    }

    public RemoteDirectory? FindDirectory(string path)
    {
        lock (_indexGate) return _dirs.Values.FirstOrDefault(d => FolderPaths.Same(d.Path, path));
    }

    // ---------- Versions précédentes ----------

    /// <summary>Versions précédentes d'un fichier, la plus récente d'abord. Les versions illisibles ou altérées sont ignorées.</summary>
    public List<FileVersion> ListVersions(Guid fileId)
    {
        var dir = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "versions", fileId.ToString());
        var list = new List<FileVersion>();
        if (!Directory.Exists(dir)) return list;
        foreach (var v in Directory.GetFiles(dir, "*.sec"))
        {
            try
            {
                var e = Read(v, "", null, checkLocation: false);
                if (e.FileId != fileId) continue;
                var stamp = DateTime.TryParseExact(System.IO.Path.GetFileNameWithoutExtension(v), "yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var t)
                    ? new DateTimeOffset(t, TimeSpan.Zero) : File.GetLastWriteTimeUtc(v);
                list.Add(new FileVersion(stamp, e.Length, e.Modified, e.AuthorSid, v));
            }
            catch (Exception ex) when (IsReadError(ex)) { }
        }
        return list.OrderByDescending(v => v.ReplacedAt).ToList();
    }

    /// <summary>
    /// Remet une version précédente : son contenu (signature vérifiée) devient la version courante, sous le nom actuel
    /// du fichier. La version courante rejoint l'historique : rien n'est perdu.
    /// </summary>
    public RemoteEntry RestoreVersion(Guid fileId, FileVersion version, string? expectedTag = null)
    {
        RequireWrite();
        var current = Find(fileId) ?? throw new FileNotFoundException(T("Fichier absent du partage (voir la corbeille).", "File missing from the share (see the recycle bin)."));
        using (var head = new FileStream(version.PhysicalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            if (EncryptedFile.ReadInfo(head, _ring.ForVersion).FileId != fileId) throw new InvalidDataException(T("Cette version appartient à un autre fichier.", "This version belongs to another file."));
        RemoteEntry restored;
        using (Quiet()) restored = WriteFromSec(version.PhysicalPath, current.Name, fileId, expectedTag ?? current.VersionTag, DateTimeOffset.UtcNow);
        Activity(ActivityKind.VersionRestored, fileId, current.Name, detail: version.ReplacedAt.ToString("O"));
        return restored;
    }

    // ---------- Corbeille ----------

    private sealed record TrashOrigin(Guid? Parent, string? DeletedBy, DateTimeOffset DeletedAt);
    private const string OriginSuffix = ".origine.json";
    /// <summary>Durée de conservation par défaut de la corbeille, avant que l'agent d'un administrateur ne la vide.</summary>
    public static readonly TimeSpan DefaultTrashRetention = TimeSpan.FromDays(90);

    /// <summary>Emplacement d'origine (identifiant du sous-dossier, rien de nominatif), auteur et date de la suppression.</summary>
    private void WriteOrigin(string trashed, Guid? parent)
    {
        try { File.WriteAllBytes(trashed + OriginSuffix, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new TrashOrigin(parent, MySid, DateTimeOffset.UtcNow), Json.Options)); }
        catch (IOException) { } // sans origine, l'élément sera restauré à la racine du dossier
    }

    private static TrashOrigin? ReadOrigin(string trashed)
    {
        try { return File.Exists(trashed + OriginSuffix) ? System.Text.Json.JsonSerializer.Deserialize<TrashOrigin>(File.ReadAllBytes(trashed + OriginSuffix), Json.Options) : null; }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return null; }
    }

    private static DateTimeOffset StampOf(string trashed)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(trashed.EndsWith(".sec") ? trashed : trashed + ".x");
        return name.Length >= 54 && DateTime.TryParseExact(name.AsSpan(37, 17), "yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var t)
            ? new DateTimeOffset(t, TimeSpan.Zero) : File.GetLastWriteTimeUtc(trashed);
    }

    /// <summary>Contenu de la corbeille, le plus récent d'abord. Les éléments illisibles (altérés) sont ignorés.</summary>
    public List<TrashItem> ListTrash()
    {
        var items = new List<TrashItem>();
        var trash = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "corbeille");
        if (!Directory.Exists(trash)) return items;
        foreach (var f in Directory.GetFiles(trash, "*.sec"))
        {
            try
            {
                var e = Read(f, "", null, checkLocation: false);
                var o = ReadOrigin(f);
                items.Add(new TrashItem(System.IO.Path.GetFileName(f), false, e.Leaf, e.Length, 1, o?.DeletedAt ?? StampOf(f), o?.DeletedBy, o?.Parent, f));
            }
            catch (Exception ex) when (IsReadError(ex)) { }
        }
        foreach (var d in Directory.GetDirectories(trash))
        {
            var meta = System.IO.Path.Combine(d, DirectoryMetaFile);
            if (!File.Exists(meta)) continue;
            try
            {
                var rd = ReadDirectory(meta, "", null, checkLocation: false);
                var secs = Directory.GetFiles(d, "*.sec", SearchOption.AllDirectories);
                var o = ReadOrigin(d);
                items.Add(new TrashItem(System.IO.Path.GetFileName(d), true, rd.Leaf, secs.Sum(x => new FileInfo(x).Length), secs.Length,
                    o?.DeletedAt ?? StampOf(d), o?.DeletedBy, o?.Parent, d));
            }
            catch (Exception ex) when (IsReadError(ex)) { }
        }
        return items.OrderByDescending(i => i.DeletedAt).ToList();
    }

    /// <summary>
    /// Remet un élément de la corbeille à son emplacement d'origine (à la racine si son sous-dossier n'existe plus).
    /// Un fichier dont le nom est déjà pris revient sous « nom (restauré).ext » ; un sous-dossier dont le nom est pris est refusé.
    /// </summary>
    /// <returns>Chemin réel de l'élément restauré.</returns>
    public string RestoreFromTrash(TrashItem item)
    {
        RequireWrite();
        if (!Guid.TryParse(item.Key.AsSpan(0, Math.Min(36, item.Key.Length)), out var id)) throw new InvalidDataException(T("Élément de corbeille inconnu.", "Unknown recycle bin item."));
        Guid? parent = item.OriginalParent is { } p && DirectoryById(p) is not null ? p : null;
        var parentPath = parent is { } pp ? DirectoryById(pp)!.Path : "";
        var target = FolderPaths.Combine(parentPath, item.Name);
        if (item.IsDirectory)
        {
            if (DirectoryById(id) is not null) throw new InvalidOperationException(T("Ce sous-dossier est déjà sur le partage.", "This subfolder is already on the share."));
            if (FindDirectory(target) is not null)
                throw new InvalidOperationException(T($"Un sous-dossier « {item.Name} » existe déjà à cet endroit : renommez-le, puis recommencez.", $"A subfolder \"{item.Name}\" already exists here: rename it, then try again."));
            var dest = System.IO.Path.Combine(PhysicalDirectory(parent), id.ToString());
            Directory.Move(item.PhysicalPath, dest);
            Guid? signedAt;
            using (var s0 = new FileStream(System.IO.Path.Combine(dest, DirectoryMetaFile), FileMode.Open, FileAccess.Read, FileShare.Read))
                signedAt = EncryptedFile.ReadInfo(s0, _ring.ForVersion).Metadata.Location;
            if (signedAt is not null && signedAt != (parent ?? Guid.Empty)) WriteDirectoryMeta(dest, id, item.Name, parent); // son sous-dossier d'origine n'existe plus
        }
        else
        {
            if (Locate(id) is not null) throw new InvalidOperationException(T("Ce fichier est déjà sur le partage.", "This file is already on the share."));
            Guid? signedAt;
            using (var s0 = new FileStream(item.PhysicalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                signedAt = EncryptedFile.ReadInfo(s0, _ring.ForVersion).Metadata.Location;
            bool sameLocation = signedAt is null || signedAt == (parent ?? Guid.Empty);
            if (sameLocation && !List().Any(e => FolderPaths.Same(e.Name, target)))
                File.Move(item.PhysicalPath, System.IO.Path.Combine(PhysicalDirectory(parent), $"{id}.sec"));
            else
            {
                // Le nom et l'emplacement sont chiffrés dans l'en-tête : un autre nom ou un autre sous-dossier
                // demande de rechiffrer (même identifiant).
                var stem = System.IO.Path.GetFileNameWithoutExtension(item.Name);
                var ext = System.IO.Path.GetExtension(item.Name);
                string candidate = target;
                if (List().Any(e => FolderPaths.Same(e.Name, candidate))) candidate = FolderPaths.Combine(parentPath, $"{stem} (restauré){ext}");
                for (int i = 2; List().Any(e => FolderPaths.Same(e.Name, candidate)); i++)
                    candidate = FolderPaths.Combine(parentPath, $"{stem} (restauré {i}){ext}");
                using (Quiet()) WriteFromSec(item.PhysicalPath, candidate, id, expectedTag: null, modified: null);
                File.Delete(item.PhysicalPath);
                target = candidate;
            }
        }
        try { File.Delete(item.PhysicalPath + OriginSuffix); } catch (IOException) { }
        Scan();
        Activity(ActivityKind.Restored, id, target);
        return target;
    }

    /// <summary>Vide la corbeille des éléments supprimés depuis plus de <paramref name="olderThan"/>. Renvoie leur nombre.</summary>
    public int PurgeTrash(TimeSpan olderThan, DateTimeOffset? now = null, Action<int, int>? progress = null)
    {
        RequireWrite();
        var limit = (now ?? DateTimeOffset.UtcNow) - olderThan;
        var trash = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "corbeille");
        if (!Directory.Exists(trash)) return 0;
        int count = 0, seen = 0;
        var entries = Directory.GetFileSystemEntries(trash).Where(e => !e.EndsWith(OriginSuffix, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var entry in entries)
        {
            progress?.Invoke(seen++, entries.Count);
            var at = ReadOrigin(entry)?.DeletedAt ?? StampOf(entry);
            if (at >= limit) continue;
            try
            {
                if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true); else File.Delete(entry);
                if (File.Exists(entry + OriginSuffix)) File.Delete(entry + OriginSuffix);
                count++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return count;
    }

    // ---------- Journal d'activité ----------

    /// <summary>Durée de conservation du journal d'activité (purgé par l'agent d'un administrateur).</summary>
    public static readonly TimeSpan ActivityRetention = TimeSpan.FromDays(400);
    /// <param name="ResealedBy">Rechiffré après un retrait par cet administrateur, qui le resigne (l'auteur reste <paramref name="Sid"/>).</param>
    private sealed record ActivityFile(uint KeyVersion, byte[] Sealed, string Sid, byte[] Signature, string? ResealedBy = null);
    private readonly AsyncLocal<int> _quiet = new();
    private string ActivityDir => System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "activite");

    /// <summary>Opération composée : un seul événement (le sien), pas ceux des écritures internes.</summary>
    private IDisposable Quiet()
    {
        _quiet.Value++;
        return new Unquiet(this);
    }
    private sealed class Unquiet(SecureFolder f) : IDisposable { public void Dispose() => f._quiet.Value--; }

    private static byte[] ActivityAad(uint keyVersion) => Algosafe.Core.Crypto.Primitives.Concat("ALGS-activite-v1"u8.ToArray(), Algosafe.Core.Crypto.Primitives.UInt32BE(keyVersion));

    /// <summary>
    /// Note un événement dans <c>.algosafe\activite\AAAA-MM\</c> : un petit fichier par événement (pas de verrou partagé),
    /// chiffré avec la clé du dossier (les noms restent cachés) et signé par son auteur. Sans effet en cas d'échec : le
    /// journal d'activité ne doit jamais bloquer une écriture.
    /// </summary>
    private void Activity(ActivityKind kind, Guid itemId, string path, string? from = null, string? detail = null)
    {
        if (_quiet.Value > 0 || _me is null) return;
        try { LogActivity(kind, itemId, path, from, detail, DateTimeOffset.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Note un événement venu de l'extérieur du dossier (ouverture d'un fichier par l'agent, par exemple).</summary>
    public void LogActivity(ActivityKind kind, Guid itemId, string path, string? from = null, string? detail = null, DateTimeOffset? at = null)
    {
        if (_me is null) return;
        var when = at ?? DateTimeOffset.UtcNow;
        var entry = new ActivityEntry(when, MySid, kind, itemId, path, from, detail);
        var plain = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(entry, Json.Options);
        var sealedBytes = Algosafe.Core.Crypto.Primitives.Seal(_ring.Current, plain, ActivityAad(_ring.CurrentVersion));
        var file = new ActivityFile(_ring.CurrentVersion, sealedBytes, MySid, _me.Sign(Algosafe.Core.Crypto.Primitives.Concat(ActivityAad(_ring.CurrentVersion), sealedBytes)));
        var dir = System.IO.Path.Combine(ActivityDir, when.UtcDateTime.ToString("yyyy-MM"));
        Directory.CreateDirectory(dir);
        var name = $"{when.UtcDateTime:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.json";
        File.WriteAllText(System.IO.Path.Combine(dir, name), System.Text.Json.JsonSerializer.Serialize(file));
    }

    /// <summary>
    /// Événements depuis <paramref name="since"/>, du plus récent au plus ancien. Seuls ceux signés par un membre (actuel
    /// ou passé) dont l'identité correspond sont gardés ; les autres sont comptés dans <paramref name="rejected"/>.
    /// </summary>
    public List<ActivityEntry> ReadActivity(DateTimeOffset since, List<string>? rejected = null)
    {
        var list = new List<ActivityEntry>();
        if (!Directory.Exists(ActivityDir)) return list;
        foreach (var month in Directory.GetDirectories(ActivityDir))
        {
            if (DateTime.TryParseExact(System.IO.Path.GetFileName(month), "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var m)
                && m.AddMonths(1) < since.UtcDateTime) continue;
            foreach (var f in Directory.EnumerateFiles(month, "*.json"))
            {
                try
                {
                    var file = System.Text.Json.JsonSerializer.Deserialize<ActivityFile>(File.ReadAllText(f))
                        ?? throw new InvalidDataException(T("vide", "empty"));
                    var signer = file.ResealedBy ?? file.Sid;
                    var keys = Journal.Entries.SelectMany(e => e.Members)
                        .Where(x => x.Sid == signer && (file.ResealedBy is null || x.Role.IsAdmin())).Select(x => x.SigningPublicKey)
                        .GroupBy(Convert.ToBase64String).Select(g => g.First());
                    var signed = Algosafe.Core.Crypto.Primitives.Concat(ActivityAad(file.KeyVersion), file.Sealed);
                    if (!keys.Any(k => Signing.SigningPublicKey.Verify(k, signed, file.Signature))) throw new InvalidDataException(T("signature invalide", "invalid signature"));
                    var key = _ring.ForVersion(file.KeyVersion) ?? throw new InvalidDataException(T($"clé v{file.KeyVersion} indisponible", $"key v{file.KeyVersion} unavailable"));
                    var entry = System.Text.Json.JsonSerializer.Deserialize<ActivityEntry>(Algosafe.Core.Crypto.Primitives.Open(key, file.Sealed, ActivityAad(file.KeyVersion)), Json.Options)
                        ?? throw new InvalidDataException(T("vide", "empty"));
                    if (entry.Sid != file.Sid) throw new InvalidDataException(T("auteur incohérent", "inconsistent author"));
                    if (entry.At >= since) list.Add(entry);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                               or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
                {
                    rejected?.Add($"{System.IO.Path.GetFileName(f)} : {ex.Message}");
                }
            }
        }
        return list.OrderByDescending(e => e.At).ToList();
    }

    /// <summary>Supprime les mois du journal d'activité plus anciens que <paramref name="olderThan"/>. Renvoie leur nombre.</summary>
    public int PurgeActivity(TimeSpan olderThan, DateTimeOffset? now = null)
    {
        RequireWrite();
        if (!Directory.Exists(ActivityDir)) return 0;
        var limit = ((now ?? DateTimeOffset.UtcNow) - olderThan).UtcDateTime;
        int count = 0;
        foreach (var month in Directory.GetDirectories(ActivityDir))
        {
            if (!DateTime.TryParseExact(System.IO.Path.GetFileName(month), "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var m)) continue;
            if (m.AddMonths(1) > limit) continue;
            try { Directory.Delete(month, recursive: true); count++; } catch (IOException) { }
        }
        return count;
    }

    // ---------- Vérification complète ----------

    /// <summary>Résultat de <see cref="Verify"/> : nombre d'éléments vérifiés et problèmes trouvés (un par ligne).</summary>
    public sealed record VerifyReport(int Files, int Versions, int TrashFiles, int ActivityEntries, List<string> Problems)
    {
        public bool Ok => Problems.Count == 0;
    }

    /// <summary>
    /// Relit tout le dossier et vérifie chaque signature jusqu'au dernier octet : fichiers et sous-dossiers (emplacement
    /// signé compris), versions précédentes, corbeille et journal d'activité. Ne modifie rien ; utile après un incident
    /// sur le serveur (droits modifiés, restauration, rançongiciel). Lit tout le contenu chiffré du dossier.
    /// </summary>
    /// <param name="work">Avancement en octets relus (fichiers actuels ; versions, corbeille et activité viennent ensuite).</param>
    public VerifyReport Verify(IProgress<string>? progress = null, IProgress<WorkProgress>? work = null)
    {
        var problems = new List<string>();
        var (_, files) = Scan(problems);
        int versions = 0, trash = 0;
        var counter = new ProgressCounter(work, files.Sum(f => f.Length + 64 * 1024), files.Count);
        for (int i = 0; i < files.Count; i++)
        {
            var f = files[i];
            progress?.Report(f.Name);
            counter.Begin(i, f.Name, f.Length, f.Length + 64 * 1024);
            try { DecryptTo(f.FileId, work is null ? Stream.Null : new ProgressWriteStream(Stream.Null, counter.Add)); }
            catch (Exception ex) when (ex is IOException || IsReadError(ex)) { problems.Add($"{f.Name} : {ex.Message}"); }
            counter.End();
            var dir = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "versions", f.FileId.ToString());
            if (!Directory.Exists(dir)) continue;
            foreach (var v in Directory.GetFiles(dir, "*.sec"))
            {
                versions++;
                if (CheckWhole(v, f.FileId) is { } err) problems.Add($"{f.Name}, version {System.IO.Path.GetFileNameWithoutExtension(v)} : {err}");
            }
        }
        var trashDir = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "corbeille");
        if (Directory.Exists(trashDir))
            foreach (var t in Directory.EnumerateFiles(trashDir, "*.sec", SearchOption.AllDirectories))
            {
                trash++;
                if (CheckWhole(t, null) is { } err) problems.Add($"corbeille, {RelativeShare(t)} : {err}");
            }
        var rejected = new List<string>();
        var activity = ReadActivity(DateTimeOffset.MinValue, rejected);
        problems.AddRange(rejected.Select(r => T($"journal d'activité : {r}", $"activity log: {r}")));
        return new VerifyReport(files.Count, versions, trash, activity.Count, problems);
    }

    /// <summary>Déchiffre <paramref name="sec"/> sans rien garder ; renvoie l'erreur, ou null si la signature est valide.</summary>
    private string? CheckWhole(string sec, Guid? expectedId)
    {
        try
        {
            using var input = new FileStream(sec, FileMode.Open, FileAccess.Read, FileShare.Read);
            var keyVersion = KeyVersionOf(input);
            input.Position = 0;
            var info = EncryptedFile.Decrypt(input, Stream.Null, _ring.ForVersion, fp => Journal.WriterKey(fp, keyVersion));
            return expectedId is { } id && info.FileId != id ? T("appartient à un autre fichier", "belongs to another file") : null;
        }
        catch (Exception ex) when (ex is IOException || IsReadError(ex)) { return ex.Message; }
    }

    // ---------- Restes d'opérations interrompues ----------

    /// <summary>Âge à partir duquel un fichier temporaire ou une marque « ouvert » est considéré comme abandonné.</summary>
    public static readonly TimeSpan LeftoverAge = TimeSpan.FromDays(1);

    /// <summary>
    /// Efface ce qu'un poste éteint ou planté au milieu d'une opération a laissé sur le partage : fichiers temporaires
    /// chiffrés de <c>.algosafe/tmp</c> (un envoi interrompu peut y laisser un gros fichier) et marques « ouvert »
    /// expirées. Seuls les éléments non modifiés depuis <see cref="LeftoverAge"/> sont effacés : une opération en cours
    /// réécrit son fichier en permanence. Renvoie le nombre d'éléments effacés.
    /// </summary>
    public int PurgeLeftovers(DateTimeOffset? now = null)
    {
        RequireWrite();
        var limit = ((now ?? DateTimeOffset.UtcNow) - LeftoverAge).UtcDateTime;
        int count = 0;
        void Sweep(string dir, string pattern)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, pattern))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(f) > limit) continue;
                    File.Delete(f);
                    count++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // encore ouvert : au prochain passage
            }
        }
        Sweep(System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "tmp"), "*.tmp");
        Sweep(OpenMarksDir, "*.json");
        Sweep(OpenMarksDir, "*.tmp");
        return count;
    }

    // ---------- Fichiers ouverts ----------

    /// <summary>Durée de validité d'une marque « ouvert » : l'agent la renouvelle tant que le fichier reste ouvert.</summary>
    public static readonly TimeSpan OpenMarkLifetime = TimeSpan.FromMinutes(10);
    /// <summary>
    /// Marque « ouvert » sur le partage. Depuis 0.32.0 elle porte le repère anonyme du poste (<c>Pc</c>, signé avec le reste),
    /// dans le nom <c>&lt;fichier&gt;_&lt;SID&gt;_&lt;poste&gt;.json</c> : une même personne connectée sur deux PC a deux marques, et un
    /// poste ne retire plus celle de l'autre. Les marques sans repère (agents plus anciens) restent lues.
    /// </summary>
    private sealed record OpenMarkFile(Guid FileId, string Sid, long At, byte[] Signature, string? Pc = null);

    private string OpenMarksDir => System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "ouverts");
    private string OpenMarkPath(Guid fileId, string sid, string pc) => System.IO.Path.Combine(OpenMarksDir, $"{fileId}_{sid}_{pc}.json");
    private static byte[] OpenMarkBytes(Guid fileId, string sid, long at, string? pc) => pc is null
        ? Algosafe.Core.Crypto.Primitives.Concat("ALGS-ouvert-v1"u8.ToArray(), fileId.ToByteArray(), System.Text.Encoding.UTF8.GetBytes(sid), Algosafe.Core.Crypto.Primitives.UInt32BE((uint)(at >> 32)), Algosafe.Core.Crypto.Primitives.UInt32BE((uint)at))
        : Algosafe.Core.Crypto.Primitives.Concat("ALGS-ouvert-v2"u8.ToArray(), fileId.ToByteArray(), System.Text.Encoding.UTF8.GetBytes(sid), [0],
            System.Text.Encoding.ASCII.GetBytes(pc), Algosafe.Core.Crypto.Primitives.UInt32BE((uint)(at >> 32)), Algosafe.Core.Crypto.Primitives.UInt32BE((uint)at));

    /// <summary>
    /// Signale aux autres postes que ce fichier est ouvert ici (identifiant du fichier, SID et repère anonyme du poste,
    /// jamais son nom), pour qu'ils préviennent avant une modification en parallèle. Signé : seul un membre peut déposer une marque.
    /// </summary>
    public void MarkOpen(Guid fileId, DateTimeOffset now)
    {
        RequireWrite();
        if (!WorkstationTag.IsValid(Pc)) throw new InvalidOperationException("Repère de poste invalide.");
        Directory.CreateDirectory(OpenMarksDir);
        long at = now.ToUnixTimeMilliseconds();
        var mark = new OpenMarkFile(fileId, MySid, at, _me!.Sign(OpenMarkBytes(fileId, MySid, at, Pc)), Pc);
        var path = OpenMarkPath(fileId, MySid, Pc);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(mark));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Retire la marque « ouvert » de ce poste (celle d'un autre poste du même compte reste).</summary>
    public void ClearOpen(Guid fileId)
    {
        try { File.Delete(OpenMarkPath(fileId, MySid, Pc)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Marques valides : signées par un membre actuel, et pas plus anciennes que <see cref="OpenMarkLifetime"/>.</summary>
    public List<OpenMark> OpenMarks(DateTimeOffset now)
    {
        var marks = new List<OpenMark>();
        if (!Directory.Exists(OpenMarksDir)) return marks;
        foreach (var f in Directory.EnumerateFiles(OpenMarksDir, "*.json"))
        {
            try
            {
                var m = System.Text.Json.JsonSerializer.Deserialize<OpenMarkFile>(File.ReadAllText(f));
                if (m?.Signature is null || m.Sid is null) continue;
                if (m.Pc is not null && !WorkstationTag.IsValid(m.Pc)) continue;
                var at = DateTimeOffset.FromUnixTimeMilliseconds(m.At);
                if (now - at > OpenMarkLifetime || at - now > OpenMarkLifetime) continue;
                var key = Journal.Current.Member(m.Sid)?.SigningPublicKey;
                if (key is null || !Signing.SigningPublicKey.Verify(key, OpenMarkBytes(m.FileId, m.Sid, m.At, m.Pc), m.Signature)) continue;
                marks.Add(new OpenMark(m.FileId, m.Sid, at, m.Pc));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        }
        return marks;
    }

    /// <summary>Marque déposée par ce poste-ci (même compte et même repère).</summary>
    public bool IsMine(OpenMark mark) => mark.Sid == MySid && mark.Pc == Pc;

    // ---------- Rechiffrement après un retrait ----------

    /// <summary>Résultat d'un passage de rechiffrement.</summary>
    public sealed record ReencryptResult(int Done, int Remaining, List<string> Errors);

    /// <summary>
    /// Rechiffre avec la clé actuelle les éléments chiffrés avec une version de clé inférieure à <paramref name="below"/>
    /// (voir <see cref="FolderJournal.RevokedBelow"/>) : fichiers, en-têtes des sous-dossiers, versions précédentes et
    /// corbeille. Le contenu, le nom et l'emplacement ne changent pas ; la signature d'origine est vérifiée avant, et le
    /// fichier est resigné par l'administrateur. Les postes qui avaient la version d'avant la reconnaissent
    /// (<see cref="FileMetadata.ReencryptedFrom"/>) : rien à télécharger, pas de conflit.
    /// </summary>
    /// <param name="maxBytes">Volume traité au plus par passage (le reste attend le passage suivant).</param>
    public ReencryptResult ReencryptOldFiles(uint below, long maxBytes = long.MaxValue)
    {
        RequireWrite();
        var errors = new List<string>();
        if (below == 0) return new(0, 0, errors);
        var candidates = new List<string>();
        foreach (var f in EncryptedItems())
        {
            try
            {
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (s.Length >= 28 && KeyVersionOf(s) < below) candidates.Add(f);
            }
            catch (IOException) { }
        }
        int done = 0;
        long bytes = 0;
        foreach (var f in candidates)
        {
            if (bytes >= maxBytes) break;
            try
            {
                long length = new FileInfo(f).Length;
                string tag = TagOf(f);
                Guid id;
                using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var head = EncryptedFile.ReadInfo(s, _ring.ForVersion);
                    // Un fichier qu'un ancien membre aurait déposé avec son ancienne clé ne doit pas être blanchi par la
                    // signature de l'administrateur : seules les versions connues de ce poste, ou d'un auteur qui écrit
                    // toujours, sont rechiffrées.
                    CheckAuthorStillAllowed(head, tag);
                    id = head.FileId;
                }
                var tmp = Reencrypt(f, id, m => m with { ReencryptedFrom = m.ReencryptedFrom ?? tag });
                try
                {
                    if (TagOf(f) != tag) { errors.Add(T($"{RelativeShare(f)} : modifié pendant le rechiffrement, repris plus tard", $"{RelativeShare(f)}: modified during re-encryption, will be retried later")); continue; }
                    File.Move(tmp, f, overwrite: true);
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
                done++;
                bytes += length;
            }
            catch (Exception ex) when (IsReadError(ex) || ex is IOException)
            {
                errors.Add($"{RelativeShare(f)} : {ex.Message}");
            }
        }
        // Journal d'activité : il contient des noms, il est donc rechiffré aussi (et resigné par l'administrateur).
        int filesLeft = candidates.Count - done, activityLeft = 0;
        if (Directory.Exists(ActivityDir))
            foreach (var f in Directory.EnumerateFiles(ActivityDir, "*.json", SearchOption.AllDirectories))
            {
                try
                {
                    var file = System.Text.Json.JsonSerializer.Deserialize<ActivityFile>(File.ReadAllText(f));
                    if (file is null || file.KeyVersion >= below) continue;
                    if (bytes >= maxBytes) { activityLeft++; continue; }
                    var key = _ring.ForVersion(file.KeyVersion) ?? throw new InvalidDataException(T($"clé v{file.KeyVersion} indisponible", $"key v{file.KeyVersion} unavailable"));
                    var plain = Algosafe.Core.Crypto.Primitives.Open(key, file.Sealed, ActivityAad(file.KeyVersion));
                    var resealed = Algosafe.Core.Crypto.Primitives.Seal(_ring.Current, plain, ActivityAad(_ring.CurrentVersion));
                    var next = new ActivityFile(_ring.CurrentVersion, resealed, file.Sid,
                        _me!.Sign(Algosafe.Core.Crypto.Primitives.Concat(ActivityAad(_ring.CurrentVersion), resealed)), MySid);
                    var tmp = f + ".tmp";
                    File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(next));
                    File.Move(tmp, f, overwrite: true);
                    done++;
                    bytes += plain.Length;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
                {
                    errors.Add(T($"journal d'activité {System.IO.Path.GetFileName(f)} : {ex.Message}", $"activity log {System.IO.Path.GetFileName(f)}: {ex.Message}"));
                }
            }
        return new(done, filesLeft + activityLeft, errors);
    }

    /// <summary>
    /// Modification simultanée de la liste d'accès sur un stockage en ligne (0.26.0) : rechiffre avec la clé actuelle les
    /// éléments chiffrés avec une version de clé d'une branche perdue du journal (<see cref="LostBranch"/>), que les autres
    /// membres ne peuvent pas ouvrir. La signature d'origine est vérifiée avec les membres de la branche ; l'élément est
    /// resigné par l'administrateur, et marqué « rechiffré depuis » pour que le poste d'origine n'y voie pas de conflit.
    /// <see cref="ReencryptResult.Remaining"/> ne compte que les éléments lisibles avec ces clés et pas encore traités.
    /// </summary>
    public ReencryptResult ReencryptLostKeyFiles(IReadOnlyDictionary<uint, byte[]> lostKeys, Func<byte[], uint, byte[]?> lostWriterKey,
        long maxBytes = long.MaxValue)
    {
        RequireWrite();
        var errors = new List<string>();
        if (lostKeys.Count == 0) return new(0, 0, errors);
        byte[]? Lost(uint v) => lostKeys.GetValueOrDefault(v);
        var candidates = new List<string>();
        foreach (var f in EncryptedItems())
        {
            try
            {
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (s.Length < 28 || !lostKeys.ContainsKey(KeyVersionOf(s))) continue;
                s.Position = 0;
                try { EncryptedFile.ReadInfo(s, _ring.ForVersion); continue; } // chiffré avec la clé gardée : rien à faire
                catch (Exception ex) when (IsReadError(ex)) { }
                s.Position = 0;
                try { EncryptedFile.ReadInfo(s, Lost); candidates.Add(f); }
                catch (Exception ex) when (IsReadError(ex)) { errors.Add($"{RelativeShare(f)} : {ex.Message}"); }
            }
            catch (IOException) { }
        }
        int done = 0, failed = 0;
        long bytes = 0;
        foreach (var f in candidates)
        {
            if (bytes >= maxBytes) break;
            try
            {
                long length = new FileInfo(f).Length;
                string tag = TagOf(f);
                Guid id;
                using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var head = EncryptedFile.ReadInfo(s, Lost);
                    CheckAuthorStillAllowed(head, tag);
                    id = head.FileId;
                }
                var tmp = Reencrypt(f, id, m => m with { ReencryptedFrom = m.ReencryptedFrom ?? tag }, Lost, lostWriterKey);
                try
                {
                    if (TagOf(f) != tag) { errors.Add(T($"{RelativeShare(f)} : modifié pendant le rechiffrement, repris plus tard", $"{RelativeShare(f)}: modified during re-encryption, will be retried later")); failed++; continue; }
                    File.Move(tmp, f, overwrite: true);
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
                done++;
                bytes += length;
            }
            catch (Exception ex) when (IsReadError(ex) || ex is IOException)
            {
                errors.Add($"{RelativeShare(f)} : {ex.Message}");
                failed++;
            }
        }
        int left = candidates.Count - done - failed;
        // Journal d'activité écrit avec une clé perdue : rescellé avec la clé actuelle.
        if (Directory.Exists(ActivityDir))
            foreach (var f in Directory.EnumerateFiles(ActivityDir, "*.json", SearchOption.AllDirectories))
            {
                try
                {
                    var file = System.Text.Json.JsonSerializer.Deserialize<ActivityFile>(File.ReadAllText(f));
                    if (file is null || Lost(file.KeyVersion) is not { } key) continue;
                    if (_ring.ForVersion(file.KeyVersion) is { } kept)
                    {
                        try { Algosafe.Core.Crypto.Primitives.Open(kept, file.Sealed, ActivityAad(file.KeyVersion)); continue; }
                        catch (System.Security.Cryptography.CryptographicException) { }
                    }
                    if (bytes >= maxBytes) { left++; continue; }
                    var plain = Algosafe.Core.Crypto.Primitives.Open(key, file.Sealed, ActivityAad(file.KeyVersion));
                    var resealed = Algosafe.Core.Crypto.Primitives.Seal(_ring.Current, plain, ActivityAad(_ring.CurrentVersion));
                    var next = new ActivityFile(_ring.CurrentVersion, resealed, file.Sid,
                        _me!.Sign(Algosafe.Core.Crypto.Primitives.Concat(ActivityAad(_ring.CurrentVersion), resealed)), MySid);
                    var tmp = f + ".tmp";
                    File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(next));
                    File.Move(tmp, f, overwrite: true);
                    done++;
                    bytes += plain.Length;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
                {
                    errors.Add(T($"journal d'activité {System.IO.Path.GetFileName(f)} : {ex.Message}", $"activity log {System.IO.Path.GetFileName(f)}: {ex.Message}"));
                }
            }
        return new(done, Math.Max(0, left), errors);
    }

    /// <summary>Fichiers chiffrés du dossier : fichiers, en-têtes des sous-dossiers, versions précédentes et corbeille.</summary>
    private IEnumerable<string> EncryptedItems() => EncryptedItemsIn(Path);

    private static IEnumerable<string> EncryptedItemsIn(string path)
    {
        var meta = System.IO.Path.Combine(path, FolderJournal.MetaDirectory);
        foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            var name = System.IO.Path.GetFileName(f);
            if (!name.EndsWith(".sec", StringComparison.OrdinalIgnoreCase) && !name.Equals(DirectoryMetaFile, StringComparison.OrdinalIgnoreCase)) continue;
            if (IsUnder(f, System.IO.Path.Combine(meta, "tmp")) || IsUnder(f, FolderJournal.JournalDirectory(path))) continue;
            yield return f;
        }
    }

    /// <summary>
    /// Première ouverture d'un dossier sur ce poste (rien d'épinglé) : le journal du partage ne doit pas être plus court
    /// que ce que montrent les fichiers. Un fichier signé par un rédacteur de la dernière entrée avec une version de clé
    /// plus récente que celle du journal prouve que des entrées ont été retirées (partage restauré, ou retour en arrière
    /// volontaire pour faire revenir un ancien membre) : le poste refuse alors d'épingler ce journal (revue du 12/12, M4).
    /// Seuls les en-têtes sont lus, sauf pour les fichiers suspects dont la signature est vérifiée en entier.
    /// </summary>
    /// <exception cref="InvalidDataException">Le journal du partage semble raccourci.</exception>
    public static void CheckNotTruncated(string path, FolderJournal journal)
    {
        var current = journal.Current;
        byte[]? Writer(byte[] fp) => current.Members
            .FirstOrDefault(m => m.Role.CanWrite() && m.Fingerprint.AsSpan().SequenceEqual(fp))?.SigningPublicKey;
        foreach (var f in EncryptedItemsIn(path))
        {
            uint? newer = null;
            try
            {
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (s.Length < 28 || KeyVersionOf(s) <= current.KeyVersion) continue;
                newer = EncryptedFile.SignedKeyVersion(s, Writer);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException
                                         or ArgumentException or InvalidDataException) { continue; }
            if (newer is { } v && v > current.KeyVersion)
                throw new InvalidDataException(T(
                    $"Le journal de clés de ce dossier semble raccourci : un fichier signé utilise la version de clé {v}, le journal s'arrête à la version {current.KeyVersion}. Ce poste ne l'adopte pas ; demandez à un administrateur du dossier de réparer le journal depuis son poste.",
                    $"This folder's key journal seems truncated: a signed file uses key version {v}, the journal stops at version {current.KeyVersion}. This PC does not adopt it; ask a folder administrator to repair the journal from their PC."));
        }
    }

    /// <summary>
    /// Versions présentes sur le partage (fichiers, sous-dossiers, versions précédentes, corbeille) que ce poste accepte :
    /// à retenir sur le poste (<see cref="KnownVersions"/>) juste avant de retirer l'accès de quelqu'un, pour pouvoir
    /// ensuite les rechiffrer. Seul l'en-tête est lu ; la signature est vérifiée au rechiffrement.
    /// </summary>
    public List<(Guid Id, string Tag)> AcceptedVersions()
    {
        var list = new List<(Guid Id, string Tag)>();
        foreach (var f in EncryptedItems())
        {
            try
            {
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var tag = EncryptedFile.VersionTag(s);
                s.Position = 0;
                var info = EncryptedFile.ReadInfo(s, _ring.ForVersion);
                CheckAuthorStillAllowed(info, tag);
                list.Add((info.FileId, tag));
            }
            catch (Exception ex) when (IsReadError(ex) || ex is IOException) { }
        }
        return list;
    }

    private static bool IsUnder(string file, string dir) =>
        System.IO.Path.GetFullPath(file).StartsWith(System.IO.Path.GetFullPath(dir).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // ---------- Outils ----------

    public static string TagOf(string secPath)
    {
        using var s = new FileStream(secPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return EncryptedFile.VersionTag(s);
    }

    /// <summary>Emplacement actuel du fichier sur le partage (null s'il n'y est plus).</summary>
    public string? Locate(Guid fileId)
    {
        string? sec;
        lock (_indexGate) _files.TryGetValue(fileId, out sec);
        if (sec is not null && File.Exists(sec)) return sec;
        var root = System.IO.Path.Combine(Path, $"{fileId}.sec");
        if (File.Exists(root)) return root;
        Scan(); // déplacé par un autre poste
        lock (_indexGate) return _files.TryGetValue(fileId, out sec) ? sec : null;
    }

    private RemoteDirectory? DirectoryById(Guid id)
    {
        RemoteDirectory? d;
        lock (_indexGate) _dirs.TryGetValue(id, out d);
        if (d is not null && Directory.Exists(d.PhysicalPath)) return d;
        Scan();
        lock (_indexGate) return _dirs.TryGetValue(id, out d) ? d : null;
    }

    private string PhysicalDirectory(Guid? dirId) =>
        dirId is null ? Path : (DirectoryById(dirId.Value) ?? throw new DirectoryNotFoundException(T("Sous-dossier absent du partage.", "Subfolder missing from the share."))).PhysicalPath;

    /// <summary>Chemin réel et identifiant du sous-dossier qui contient un fichier .sec.</summary>
    private (string Rel, Guid? Id) DirectoryOf(string sec)
    {
        var dir = System.IO.Path.GetDirectoryName(sec)!;
        if (string.Equals(System.IO.Path.GetFullPath(dir).TrimEnd('\\', '/'), System.IO.Path.GetFullPath(Path).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return ("", null);
        if (Guid.TryParse(System.IO.Path.GetFileName(dir), out var id) && DirectoryById(id) is { } d) return (d.Path, d.DirId);
        throw new InvalidDataException(T("Fichier hors de l'arborescence du dossier.", "File outside the folder tree."));
    }

    /// <summary>
    /// Rechiffre et resigne un fichier du partage avec des métadonnées modifiées, en flux (rien en clair sur le disque,
    /// pas tout le fichier en mémoire). Le contenu n'est accepté que si la signature d'origine est valide : sinon le
    /// déchiffrement échoue en fin de lecture et le fichier temporaire est effacé. Renvoie ce fichier temporaire.
    /// </summary>
    private string Reencrypt(string sec, Guid fileId, Func<FileMetadata, FileMetadata> change,
        Func<uint, byte[]?>? keyFor = null, Func<byte[], uint, byte[]?>? writerKey = null)
    {
        keyFor ??= _ring.ForVersion;
        writerKey ??= Journal.WriterKey;
        var tmp = PendingPath(fileId);
        try
        {
            FileInfoSec head0;
            using (var head = new FileStream(sec, FileMode.Open, FileAccess.Read, FileShare.Read))
                head0 = EncryptedFile.ReadInfo(head, keyFor);
            // Renommage, déplacement, restauration : jamais de quoi blanchir une version refusée sous une nouvelle signature.
            CheckAuthorStillAllowed(head0, TagOf(sec));
            var meta = head0.Metadata;
            var pipe = new System.IO.Pipelines.Pipe();
            var producer = Task.Run(() =>
            {
                var writer = pipe.Writer.AsStream();
                try
                {
                    using var input = new FileStream(sec, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var keyVersion = KeyVersionOf(input);
                    var verified = EncryptedFile.Decrypt(input, writer, keyFor, fp => writerKey(fp, keyVersion));
                    // Les métadonnées reprises ont été lues avant la vérification : elles doivent être celles que l'auteur a signées
                    // (fichier remplacé entre les deux lectures sinon).
                    if (verified.FileId != head0.FileId || verified.Metadata != meta)
                        throw new InvalidDataException(T("Fichier remplacé pendant sa lecture.", "File replaced while being read."));
                    pipe.Writer.Complete();
                }
                catch (Exception ex) { pipe.Writer.Complete(ex); throw; }
            });
            Exception? encryptError = null;
            using (var reader = pipe.Reader.AsStream()) // fermé : le déchiffrement n'attend plus personne
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            {
                try { EncryptedFile.Encrypt(reader, output, change(meta), _ring.Current, _ring.CurrentVersion, _me!, fileId); }
                catch (Exception ex) { encryptError = ex; }
                if (encryptError is null) output.Flush(flushToDisk: true);
            }
            producer.GetAwaiter().GetResult(); // l'erreur d'origine d'abord (signature invalide…)
            if (encryptError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(encryptError);
            return tmp;
        }
        catch
        {
            if (File.Exists(tmp)) File.Delete(tmp);
            throw;
        }
    }

    private void WriteDirectoryMeta(string phys, Guid dirId, string leaf, Guid? parentId)
    {
        var tmp = System.IO.Path.Combine(MetaDir("tmp"), $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                EncryptedFile.Encrypt(new MemoryStream(), output, new FileMetadata(leaf, 0, DateTimeOffset.UtcNow, parentId ?? Guid.Empty), _ring.Current, _ring.CurrentVersion, _me!, dirId);
            File.Move(tmp, System.IO.Path.Combine(phys, DirectoryMetaFile), overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    // En-têtes déjà lus, par fichier : sur un partage réseau, chaque passage relisait (et déchiffrait) l'en-tête de tous
    // les fichiers. Un en-tête n'est relu que si la taille ou la date du fichier a changé. Le cache vit avec cette
    // instance : un changement de liste d'accès rouvre le dossier, donc revérifie tout.
    private readonly Dictionary<string, (long Length, DateTime Written, DateTime Created, FileInfoSec Info, string Tag)> _headerCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _cacheGate = new();
    private static readonly TimeSpan FreshWrite = TimeSpan.FromSeconds(2);
    /// <summary>Nombre d'en-têtes réellement lus sur le partage (pour les essais).</summary>
    public int HeaderReads { get; private set; }

    private (FileInfoSec Info, string Tag) Header(FileInfo fi, Func<FileStream, (FileInfoSec, string)> read)
    {
        long length = fi.Length;
        var written = fi.LastWriteTimeUtc;
        var created = fi.CreationTimeUtc; // chaque version est un nouveau fichier : même taille et même date ne suffisent pas
        lock (_cacheGate)
            if (_headerCache.TryGetValue(fi.FullName, out var c) && c.Length == length && c.Written == written && c.Created == created) return (c.Info, c.Tag);
        using var s = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var (info, tag) = read(s);
        lock (_cacheGate)
        {
            HeaderReads++;
            // Fichier écrit il y a moins de 2 s : une nouvelle écriture dans le même intervalle d'horloge du système de
            // fichiers garderait la même date. Pas mis en cache tant qu'il est aussi récent (comme git pour son index).
            if (DateTime.UtcNow - written >= FreshWrite)
                _headerCache[fi.FullName] = (length, written, created, info, tag);
            else _headerCache.Remove(fi.FullName);
        }
        return (info, tag);
    }

    private RemoteDirectory ReadDirectory(string meta, string parentPath, Guid? parentId, bool checkLocation = true) =>
        ReadDirectory(new FileInfo(meta), parentPath, parentId, checkLocation);

    private RemoteDirectory ReadDirectory(FileInfo meta, string parentPath, Guid? parentId, bool checkLocation = true)
    {
        var (info, tag) = Header(meta, s =>
        {
            var t = EncryptedFile.VersionTag(s);
            var keyVersion = KeyVersionOf(s);
            s.Position = 0;
            // Le nom d'un sous-dossier est signé comme un fichier : un lecteur ne peut pas le changer.
            return (EncryptedFile.Decrypt(s, Stream.Null, _ring.ForVersion, fp => Journal.WriterKey(fp, keyVersion)), t);
        });
        FolderPaths.CheckLeaf(info.Metadata.Name);
        if (checkLocation) CheckLocation(info.Metadata, parentId);
        return new RemoteDirectory(info.FileId, FolderPaths.Combine(parentPath, info.Metadata.Name), parentId, tag, meta.DirectoryName!);
    }

    private RemoteEntry Read(string sec, string dirPath, Guid? parentId, bool checkLocation = true) =>
        Read(new FileInfo(sec), dirPath, parentId, checkLocation);

    private RemoteEntry Read(FileInfo sec, string dirPath, Guid? parentId, bool checkLocation = true)
    {
        var (info, tag) = Header(sec, s =>
        {
            var t = EncryptedFile.VersionTag(s);
            s.Position = 0;
            return (EncryptedFile.ReadInfo(s, _ring.ForVersion), t);
        });
        return ToEntry(info, tag, sec.FullName, dirPath, parentId, checkLocation);
    }

    private RemoteEntry ToEntry(FileInfoSec info, string tag, string sec, string dirPath, Guid? parentId, bool checkLocation = true)
    {
        FolderPaths.CheckLeaf(info.Metadata.Name);
        if (checkLocation) CheckLocation(info.Metadata, parentId);
        // La liste ne lit que l'en-tête (la signature complète est vérifiée à l'ouverture) : on écarte au moins un fichier
        // dont l'auteur annoncé n'avait pas le droit d'écrire avec cette clé (un lecteur qui fabrique un fichier).
        if (Journal.WriterKey(info.AuthorFingerprint, info.FolderKeyVersion) is null)
            throw new InvalidDataException(T("auteur sans droit d'écriture dans ce dossier : refusé", "author not allowed to write in this folder: refused"));
        return new(info.FileId, FolderPaths.Combine(dirPath, info.Metadata.Name), info.Metadata.Length, info.Metadata.Modified,
            info.FolderKeyVersion, Journal.AuthorSid(info.AuthorFingerprint), tag, sec, parentId, info.Metadata.ReencryptedFrom,
            info.Metadata.Revision, info.Metadata.Marks);
    }

    /// <summary>
    /// Un fichier ou un sous-dossier déplacé à la main sur le partage (hors d'Algosafe) n'est pas à l'emplacement signé
    /// par son auteur : il est refusé (le poste garde sa copie) au lieu d'apparaître ailleurs.
    /// </summary>
    private static void CheckLocation(FileMetadata m, Guid? parentId)
    {
        if (m.Location is { } signed && signed != (parentId ?? Guid.Empty))
            throw new InvalidDataException(T("emplacement non signé : déplacé hors d'Algosafe", "unsigned location: moved outside Algosafe"));
    }

    /// <summary>Signature de l'utilisateur sur des données propres à Algosafe (marque de retrait du chiffrement…).</summary>
    internal byte[] SignAsMe(byte[] data)
    {
        RequireWrite();
        return _me!.Sign(data);
    }

    private void RequireWrite()
    {
        if (WriteBlocked is { } why) throw new UnauthorizedAccessException(why);
        if (!CanWrite) throw new UnauthorizedAccessException(T("Vous n'avez pas le droit d'écrire dans ce dossier.", "You are not allowed to write in this folder."));
    }

    private string RelativeShare(string p) => System.IO.Path.GetRelativePath(Path, p);

    /// <summary>Range <paramref name="sec"/> dans les versions précédentes ; renvoie son nouvel emplacement.</summary>
    private string ArchiveVersion(Guid id, string sec)
    {
        var dir = MetaDir(System.IO.Path.Combine("versions", id.ToString()));
        // Deux enregistrements dans la même milliseconde : la version suivante prend la milliseconde d'après.
        var at = DateTime.UtcNow;
        string target;
        while (File.Exists(target = System.IO.Path.Combine(dir, $"{at:yyyyMMddHHmmssfff}.sec"))) at = at.AddMilliseconds(1);
        File.Move(sec, target);
        return target;
    }

    /// <summary>
    /// Ménage des versions précédentes. Fait une fois la nouvelle version en place, et jamais bloquant : une vieille version
    /// tenue par une sauvegarde du serveur, ou protégée par ses droits, sera effacée une prochaine fois.
    /// </summary>
    private void PruneVersions(Guid id)
    {
        var dir = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, "versions", id.ToString());
        List<string> names;
        try { names = Directory.GetFiles(dir, "*.sec").Select(f => System.IO.Path.GetFileNameWithoutExtension(f)).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var old in VersionsToPrune(names, DateTime.UtcNow))
            try { File.Delete(System.IO.Path.Combine(dir, old + ".sec")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Versions précédentes à effacer (noms horodatés « yyyyMMddHHmmssfff », UTC). L'enregistrement automatique des
    /// applications pouvant créer des dizaines de versions par jour, la conservation se fait par durée et non par
    /// nombre seulement : les 10 dernières, toutes celles des dernières 24 h (50 au plus), la dernière de chaque jour
    /// pendant 30 jours, la dernière de chaque semaine jusqu'à 6 mois.
    /// </summary>
    public static List<string> VersionsToPrune(IEnumerable<string> names, DateTime nowUtc)
    {
        var dated = new List<(string Name, DateTime At)>();
        var undated = new List<string>();
        foreach (var n in names)
        {
            if (DateTime.TryParseExact(n, "yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var at))
                dated.Add((n, at));
            else undated.Add(n); // nom inattendu : jamais effacé ici
        }
        var newestFirst = dated.OrderByDescending(d => d.Name, StringComparer.Ordinal).ToList();
        var keep = new HashSet<string>(newestFirst.Take(KeptVersions).Select(d => d.Name), StringComparer.Ordinal);
        foreach (var d in newestFirst.Where(d => nowUtc - d.At <= TimeSpan.FromDays(1)).Take(MaxRecentVersions)) keep.Add(d.Name);
        var days = new HashSet<DateTime>();
        var weeks = new HashSet<DateTime>();
        foreach (var d in newestFirst)
        {
            var age = nowUtc - d.At;
            if (age <= VersionDailyUntil) { if (days.Add(d.At.Date)) keep.Add(d.Name); }
            else if (age <= VersionWeeklyUntil)
            {
                var monday = d.At.Date.AddDays(-(((int)d.At.DayOfWeek + 6) % 7));
                if (weeks.Add(monday)) keep.Add(d.Name);
            }
        }
        return newestFirst.Where(d => !keep.Contains(d.Name)).Select(d => d.Name).ToList();
    }

    private string MetaDir(string sub)
    {
        var d = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, sub);
        Directory.CreateDirectory(d);
        return d;
    }

    private static uint KeyVersionOf(Stream s)
    {
        long pos = s.Position;
        s.Position = 24;
        var b = new byte[4];
        s.ReadExactly(b);
        s.Position = pos;
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b);
    }

    internal static bool IsReadError(Exception ex) =>
        ex is UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException
            or EndOfStreamException or ArgumentException;

    public void Dispose() { _ring.Dispose(); _me?.Dispose(); }
}

/// <summary>Flux d'écriture qui ne garde que l'empreinte SHA-256 de ce qu'il reçoit.</summary>
internal sealed class HashingSink : Stream
{
    private readonly System.Security.Cryptography.IncrementalHash _hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
    private long _length;
    public byte[] Hash() => _hash.GetCurrentHash();
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _length;
    public override long Position { get => _length; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer) { _hash.AppendData(buffer); _length += buffer.Length; }
    protected override void Dispose(bool disposing) { if (disposing) _hash.Dispose(); base.Dispose(disposing); }
}
