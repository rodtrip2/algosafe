using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;

namespace Algosafe.Core.Search;

/// <summary>
/// Index de recherche dans le contenu d'un dossier, gardé sur ce poste seulement (jamais sur le partage) et toujours
/// chiffré sur le disque : AES-256-GCM avec une clé aléatoire protégée pour le seul compte de l'utilisateur
/// (DPAPI-NG, ou l'identité sans domaine et sa protection TPM / clé de sécurité). Il n'est déchiffré qu'en mémoire,
/// par l'agent. Il contient, pour chaque fichier, ses mots distincts sans accents ; jamais le texte lui-même.
/// Le mode parano n'en a pas : l'agent l'efface.
/// </summary>
public sealed class ContentIndex
{
    private static readonly byte[] Magic = "ASIX"u8.ToArray();
    private const byte FormatVersion = 2; // 2 : mots coupés par la mise en forme recollés (index local, reconstruit tout seul)

    /// <summary>Un fichier de l'index. <paramref name="Terms"/> : mots triés (ordre ordinal), pour chercher par préfixe.</summary>
    public sealed record Entry(Guid FileId, string Name, string Tag, string[] Terms);

    /// <summary>Un fichier à indexer : identifiant, chemin réel, étiquette de version (change à chaque modification), taille.</summary>
    public sealed record Source(Guid FileId, string Name, string Tag, long Length);

    public sealed record Hit(Guid FileId, string Name);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly byte[] _key;
    private readonly byte[] _wrappedKey;
    private readonly Guid _folderId;

    private ContentIndex(Guid folderId, byte[] key, byte[] wrappedKey) { _folderId = folderId; _key = key; _wrappedKey = wrappedKey; }

    public int Count { get { lock (_gate) return _entries.Count; } }

    /// <summary>
    /// Ouvre l'index de <paramref name="path"/>, ou en crée un vide (absent, illisible, ou protégé pour un autre compte :
    /// il sera reconstruit).
    /// </summary>
    public static ContentIndex Open(string path, Guid folderId, IMemberKeyProtector protector)
    {
        try
        {
            if (File.Exists(path)) return Read(File.ReadAllBytes(path), folderId, protector);
        }
        catch (Exception ex) when (ex is InvalidDataException or CryptographicException or JsonException or IOException or ArgumentOutOfRangeException) { }
        var key = Primitives.RandomKey();
        return new ContentIndex(folderId, key, protector.Protect(protector.CurrentUserSid, key));
    }

    private static ContentIndex Read(byte[] data, Guid folderId, IMemberKeyProtector protector)
    {
        using var reader = new BinaryReader(new MemoryStream(data));
        if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic) || reader.ReadByte() != FormatVersion)
            throw new InvalidDataException("Index de recherche : format inconnu.");
        var wrapped = reader.ReadBytes(reader.ReadInt32());
        var key = protector.TryUnprotect(wrapped) ?? throw new CryptographicException("Index de recherche d'un autre compte.");
        var sealedData = reader.ReadBytes((int)(data.Length - reader.BaseStream.Position));
        var plain = Primitives.Open(key, sealedData, Aad(folderId));
        var index = new ContentIndex(folderId, key, wrapped);
        using var gz = new GZipStream(new MemoryStream(plain), CompressionMode.Decompress);
        var stored = JsonSerializer.Deserialize<Stored[]>(gz) ?? [];
        foreach (var s in stored) index._entries[s.Id] = new Entry(s.Id, s.Name, s.Tag, s.Terms.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        CryptographicOperations.ZeroMemory(plain);
        return index;
    }

    private sealed record Stored(Guid Id, string Name, string Tag, string Terms);

    private static byte[] Aad(Guid folderId) => [.. Magic, FormatVersion, .. folderId.ToByteArray()];

    /// <summary>Écrit l'index chiffré (fichier temporaire puis remplacement : jamais d'index à moitié écrit).</summary>
    public void Save(string path)
    {
        byte[] plain;
        lock (_gate)
        {
            using var buffer = new MemoryStream();
            using (var gz = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
                JsonSerializer.Serialize(gz, _entries.Values.Select(e => new Stored(e.FileId, e.Name, e.Tag, string.Join(' ', e.Terms))).ToArray());
            plain = buffer.ToArray();
        }
        var sealedData = Primitives.Seal(_key, plain, Aad(_folderId));
        CryptographicOperations.ZeroMemory(plain);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var w = new BinaryWriter(f))
        {
            w.Write(Magic); w.Write(FormatVersion);
            w.Write(_wrappedKey.Length); w.Write(_wrappedKey);
            w.Write(sealedData);
        }
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Efface l'index d'un dossier (mode parano, dossier retiré, accès perdu).</summary>
    public static bool Delete(string path)
    {
        bool existed = File.Exists(path);
        try { File.Delete(path); File.Delete(path + ".tmp"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return existed;
    }

    public sealed record UpdateResult(int Indexed, int Removed, int Renamed, int Remaining)
    {
        public bool Changed => Indexed + Removed + Renamed > 0;
    }

    /// <summary>
    /// Met l'index à jour d'après la liste des fichiers du dossier : retire les fichiers disparus, renomme, et lit les
    /// fichiers nouveaux ou modifiés, au plus <paramref name="byteBudget"/> octets par appel (la suite au passage suivant).
    /// <paramref name="open"/> déchiffre un fichier en mémoire ; un fichier altéré est noté sans mots (réessayé s'il change),
    /// un fichier momentanément inaccessible est repris au passage suivant. Annulation : <see cref="OperationCanceledException"/>.
    /// </summary>
    public UpdateResult Update(IReadOnlyCollection<Source> files, Func<Guid, Stream> open, long byteBudget, CancellationToken ct = default)
    {
        int removed = 0, indexed = 0, renamed = 0;
        var todo = new List<Source>();
        lock (_gate)
        {
            var present = files.Select(f => f.FileId).ToHashSet();
            foreach (var id in _entries.Keys.Where(id => !present.Contains(id)).ToList()) { _entries.Remove(id); removed++; }
            foreach (var f in files)
            {
                if (_entries.TryGetValue(f.FileId, out var e) && e.Tag == f.Tag)
                {
                    if (e.Name != f.Name) { _entries[f.FileId] = e with { Name = f.Name }; renamed++; }
                    continue;
                }
                todo.Add(f);
            }
        }
        long spent = 0;
        int remaining = todo.Count;
        // Les plus petits d'abord : beaucoup de fichiers cherchables vite.
        foreach (var f in todo.OrderBy(f => f.Length))
        {
            ct.ThrowIfCancellationRequested();
            string[] terms = [];
            if (TextExtractor.Supports(f.Name) && f.Length <= TextExtractor.MaxFileSize) // les autres ne sont pas lus : ils ne coûtent rien
            {
                if (spent > 0 && spent + f.Length > byteBudget) continue;
                spent += f.Length;
                try
                {
                    using var content = open(f.FileId);
                    if (TextExtractor.Extract(f.Name, content) is { } text)
                    {
                        terms = [.. TextExtractor.Terms(text)];
                        Array.Sort(terms, StringComparer.Ordinal);
                    }
                }
                // Partage injoignable, fichier en cours d'écriture : réessayé au passage suivant.
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                // Fichier altéré, signature refusée ou texte impossible à lire : noté sans mots, réessayé quand il change.
                catch (Exception ex) when (ex is InvalidDataException or CryptographicException or ArgumentException or NotSupportedException) { }
            }
            lock (_gate) _entries[f.FileId] = new Entry(f.FileId, f.Name, f.Tag, terms);
            indexed++;
            remaining--;
        }
        return new UpdateResult(indexed, removed, renamed, remaining);
    }

    /// <summary>Fichiers dont le contenu contient tous les mots de <paramref name="query"/> (chacun au début d'un mot).</summary>
    public List<Hit> Search(string query, int max = 1000)
    {
        var words = TextExtractor.QueryWords(query);
        var hits = new List<Hit>();
        if (words.Length == 0) return hits;
        lock (_gate)
        {
            foreach (var e in _entries.Values)
            {
                if (e.Terms.Length == 0 || !words.All(w => HasPrefix(e.Terms, w))) continue;
                hits.Add(new Hit(e.FileId, e.Name));
                if (hits.Count >= max) break;
            }
        }
        hits.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return hits;
    }

    private static bool HasPrefix(string[] sorted, string prefix)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (string.CompareOrdinal(sorted[mid], prefix) < 0) lo = mid + 1; else hi = mid;
        }
        return lo < sorted.Length && sorted[lo].StartsWith(prefix, StringComparison.Ordinal);
    }
}
