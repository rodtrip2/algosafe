using System.Security.Cryptography;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Entrées valides du journal perdues lors d'une modification simultanée de la liste d'accès sur un stockage en ligne
/// (0.26.0) : deux administrateurs ont écrit la même entrée sur deux postes avant d'être synchronisés, le fournisseur n'en a
/// gardé qu'une sous le vrai nom. <see cref="ForkPoint"/> est la dernière entrée commune, encore dans le journal.
/// </summary>
public sealed record LostBranch(FolderKeyRecord ForkPoint, IReadOnlyList<FolderKeyRecord> Entries, IReadOnlyList<string> Files)
{
    public FolderKeyRecord Tip => Entries[^1];

    /// <summary>La branche avait créé des versions de clé que le journal gardé ne connaît pas (fichiers chiffrés avec elles).</summary>
    public bool HasLostKeys => Tip.KeyVersion > ForkPoint.KeyVersion;

    /// <summary>Clé publique d'un auteur qui avait le droit d'écrire avec une version de clé de la branche.</summary>
    public byte[]? WriterKey(byte[] fingerprint, uint keyVersion) =>
        Entries.Where(e => e.KeyVersion == keyVersion).SelectMany(e => e.Members)
            .FirstOrDefault(m => m.Role.CanWrite() && m.Fingerprint.AsSpan().SequenceEqual(fingerprint))?.SigningPublicKey;
}

/// <summary>Ce que la branche perdue change encore par rapport au journal gardé.</summary>
public sealed record MergePlan(IReadOnlyList<MemberEntry> Members, bool Rotate, IReadOnlyList<string> Removed,
    IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> NotReplayed)
{
    public bool Empty => Removed.Count == 0 && Added.Count == 0 && Changed.Count == 0;
}

/// <summary>
/// Réunion automatique des modifications simultanées de la liste d'accès (0.26.0). Aucun changement de format : la
/// modification perdue est refaite par une nouvelle entrée ordinaire, signée par un administrateur, et les fichiers
/// chiffrés entre-temps avec une version de clé perdue sont rechiffrés avec la clé actuelle.
/// <para>
/// Règles : un retrait est toujours refait (le plus sûr l'emporte) ; si les deux administrateurs ont changé le rôle ou la
/// date de fin d'accès d'une même personne, le plus restrictif l'emporte. Rien n'est jamais élargi automatiquement
/// (revue du 12/12, C1) : un ajout, une promotion ou une prolongation de la branche est seulement signalé, à refaire par
/// un administrateur avec « Partager ». Les clés de récupération suivent la liste des services (réappliquées par l'agent),
/// et une transmission de propriété perdue est à refaire par le propriétaire.
/// <para>
/// Une branche n'est retenue que si elle est récente (l'entrée du journal qui suit son point commun a moins de
/// <see cref="MaxForkAge"/>) et si tous ses auteurs sont encore administrateurs du journal actuel : un administrateur
/// retiré ne peut pas fabriquer une « modification simultanée » à partir d'une entrée où il l'était encore.
/// </para>
/// </para>
/// </summary>
public static class JournalMerge
{
    public const string AsideDirectory = "journal-ecarte";
    /// <summary>Copies en conflit laissées par le fournisseur.</summary>
    public const string ConflictSuffix = "-conflit";
    /// <summary>Entrées d'un poste remplacées sur le partage par celles d'un autre poste.</summary>
    public const string ReplacedSuffix = "-remplace";
    /// <summary>Branches déjà réunies (gardées pour mémoire).</summary>
    public const string MergedSuffix = "-reunie";
    /// <summary>
    /// Âge maximal d'une modification simultanée : au-delà, l'entrée du journal qui a remplacé la branche a été vue par
    /// tous les postes synchronisés depuis longtemps, et une « branche perdue » ne peut être qu'une fabrication.
    /// </summary>
    public static readonly TimeSpan MaxForkAge = TimeSpan.FromDays(7);

    public static string AsideRoot(string folder) => Path.Combine(folder, FolderJournal.MetaDirectory, AsideDirectory);

    private static string NewAside(string folder, string suffix) =>
        Path.Combine(AsideRoot(folder), DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + suffix);

    /// <summary>
    /// Stockage en ligne : le journal du partage a-t-il pu être remplacé par une vraie modification simultanée ? Faux si une
    /// entrée qui a pris la place de celles de ce poste est signée par quelqu'un qui n'est plus administrateur dans la dernière
    /// entrée vérifiée par ce poste (un administrateur retiré qui remplace l'entrée de son retrait), ou si les entrées
    /// remplacées sont plus anciennes que <see cref="MaxForkAge"/> (revue du 12/12, C1). Le poste garde alors sa marque de
    /// dernière entrée et refuse le journal du partage.
    /// </summary>
    /// <param name="onShare">Entrées du partage qui divergent de celles vérifiées par ce poste.</param>
    /// <param name="replaced">Entrées vérifiées par ce poste qu'elles remplacent (la dernière est la plus récente vue).</param>
    public static bool ReplacementAcceptable(IReadOnlyList<byte[]> onShare, IReadOnlyList<byte[]> replaced, DateTimeOffset now)
    {
        if (onShare.Count == 0 || replaced.Count == 0) return false;
        try
        {
            var lastSeen = FolderKeyRecord.FromJson(replaced[^1]);
            if (FolderKeyRecord.FromJson(replaced[0]).Timestamp < now - MaxForkAge) return false;
            foreach (var bytes in onShare)
            {
                var r = FolderKeyRecord.FromJson(bytes);
                if (r.FolderId != lastSeen.FolderId || lastSeen.Member(r.AuthorSid)?.Role.IsAdmin() != true) return false;
            }
            return true;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or NotSupportedException) { return false; }
    }

    /// <summary>
    /// Garde dans <c>journal-ecarte\&lt;date&gt;-remplace</c> des entrées vérifiées par ce poste qui ne sont plus sur le partage
    /// (remplacées par celles d'un autre poste), pour qu'un administrateur les réunisse. Renvoie le nombre d'entrées gardées.
    /// </summary>
    public static int KeepReplaced(string folder, IEnumerable<byte[]> entries)
    {
        var list = entries.ToList();
        if (list.Count == 0) return 0;
        var dir = NewAside(folder, ReplacedSuffix);
        Directory.CreateDirectory(dir);
        foreach (var bytes in list)
        {
            var record = FolderKeyRecord.FromJson(bytes);
            File.WriteAllBytes(Path.Combine(dir, $"{record.Sequence:D6}.json"), bytes);
        }
        return list.Count;
    }

    /// <summary>
    /// Branches perdues encore à réunir : entrées mises de côté qui suivent légitimement une entrée du journal (signées par
    /// un administrateur de celle-ci, chaînées) sans y figurer. Les fichiers illisibles ou falsifiés sont ignorés.
    /// </summary>
    public static IReadOnlyList<LostBranch> Find(FolderJournal journal, Func<long, Services.ServiceListRecord?>? services = null, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var root = AsideRoot(journal.Folder);
        if (!Directory.Exists(root)) return [];
        var inJournal = journal.Entries.ToDictionary(e => Convert.ToHexString(e.Hash()));
        var candidates = new Dictionary<string, (FolderKeyRecord Record, List<string> Files)>();
        foreach (var dir in Directory.GetDirectories(root).Order(StringComparer.Ordinal))
        {
            var leaf = Path.GetFileName(dir);
            if (!leaf.EndsWith(ConflictSuffix, StringComparison.Ordinal) && !leaf.EndsWith(ReplacedSuffix, StringComparison.Ordinal)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.json").Order(StringComparer.Ordinal))
            {
                try
                {
                    var record = FolderKeyRecord.FromJson(Files.ShareLimits.ReadAllBytes(f, Files.ShareLimits.ChainEntry));
                    if (record.FolderId != journal.Current.FolderId) continue;
                    var hash = Convert.ToHexString(record.Hash());
                    if (inJournal.ContainsKey(hash)) { candidates.Remove(hash); MarkFile(f); continue; }
                    if (candidates.TryGetValue(hash, out var known)) known.Files.Add(f);
                    else candidates[hash] = (record, new List<string> { f });
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
            }
        }
        var branches = new List<LostBranch>();
        var used = new HashSet<string>();
        foreach (var (hash, c) in candidates.OrderBy(c => c.Value.Record.Sequence))
        {
            if (used.Contains(hash) || c.Record.PreviousHash is null) continue;
            if (!inJournal.TryGetValue(Convert.ToHexString(c.Record.PreviousHash), out var fork)) continue;
            if (!Verifies(fork, c.Record, services)) continue;
            // Branche trop ancienne : l'entrée gardée après le point commun date de plus de MaxForkAge.
            if (journal.Entries.FirstOrDefault(e => e.Sequence == fork.Sequence + 1) is { } keptAfter && keptAfter.Timestamp < at - MaxForkAge) continue;
            var entries = new List<FolderKeyRecord> { c.Record };
            var files = new List<string>(c.Files);
            used.Add(hash);
            while (true)
            {
                var tailHash = entries[^1].Hash();
                var next = candidates.FirstOrDefault(n => !used.Contains(n.Key) && n.Value.Record.PreviousHash is { } p
                    && p.AsSpan().SequenceEqual(tailHash) && Verifies(entries[^1], n.Value.Record, services));
                if (next.Key is null) break;
                used.Add(next.Key);
                entries.Add(next.Value.Record);
                files.AddRange(next.Value.Files);
            }
            // Chaque auteur de la branche doit être encore administrateur aujourd'hui (pas un administrateur retiré depuis).
            if (!entries.All(e => journal.Current.Member(e.AuthorSid)?.Role.IsAdmin() == true)) continue;
            branches.Add(new LostBranch(fork, entries, files));
        }
        return branches;
    }

    private static bool Verifies(FolderKeyRecord previous, FolderKeyRecord next, Func<long, Services.ServiceListRecord?>? services)
    {
        try { FolderKeys.VerifySuccessor(previous, next, services); return true; }
        catch (InvalidDataException) { return false; }
    }

    /// <summary>Ce que la branche change encore, appliqué à la liste d'accès actuelle <paramref name="current"/>.</summary>
    public static MergePlan Plan(LostBranch branch, FolderKeyRecord current)
    {
        var fork = branch.ForkPoint;
        var tip = branch.Tip;
        var members = current.Members.ToList();
        var removed = new List<string>();
        var added = new List<string>();
        var changed = new List<string>();
        var notReplayed = new List<string>();
        bool rotate = false;

        // Retraits : toujours refaits, sauf le propriétaire actuel.
        foreach (var f in fork.Members.Where(f => tip.Member(f.Sid) is null))
        {
            var i = members.FindIndex(m => m.Sid == f.Sid);
            if (i < 0) continue;
            if (members[i].Role == Role.Owner) { notReplayed.Add(T($"retrait de {f.Sid} (devenu propriétaire)", $"removal of {f.Sid} (now owner)")); continue; }
            members.RemoveAt(i);
            removed.Add(f.Sid);
            rotate = true;
        }
        // Ajouts : refaits si la personne n'est pas déjà membre.
        foreach (var t in tip.Members.Where(t => fork.Member(t.Sid) is null))
        {
            var j = members.FindIndex(m => m.Sid == t.Sid);
            if (j >= 0)
            {
                // Ajoutée des deux côtés : le rôle le plus restreint et la fin d'accès la plus proche.
                var c = members[j];
                if (c.Role == Role.Owner || t.Role == Role.Owner) continue;
                var role = Stricter(c.Role, t.Role);
                var expires = role.IsAdmin() ? null : Earlier(c.Expires, t.Expires);
                if (role == c.Role && expires == c.Expires) continue;
                if (c.Role.CanWrite() && !role.CanWrite()) rotate = true;
                members[j] = c with { Role = role, Expires = expires };
                changed.Add(t.Sid);
                continue;
            }
            // Jamais d'ajout automatique : la clé et le rôle viennent de la branche, qu'un administrateur doit confirmer.
            notReplayed.Add(T($"ajout de {t.Sid} ({t.Role.ToDisplay()}), à refaire avec « Partager »", $"addition of {t.Sid} ({t.Role.ToDisplay()}), to redo with \"Share\""));
        }
        // Rôles et dates de fin d'accès changés des deux côtés : le plus restrictif l'emporte.
        foreach (var t in tip.Members)
        {
            if (fork.Member(t.Sid) is not { } f) continue;
            var i = members.FindIndex(m => m.Sid == t.Sid);
            if (i < 0 || removed.Contains(t.Sid)) continue;
            var c = members[i];
            var role = c.Role;
            if (f.Role != t.Role && f.Role != Role.Owner && t.Role != Role.Owner && c.Role != Role.Owner)
            {
                role = c.Role == f.Role ? t.Role : Stricter(c.Role, t.Role);
                // Jamais de promotion automatique.
                if (Rank(role) > Rank(c.Role))
                {
                    notReplayed.Add(T($"rôle {t.Role.ToDisplay()} pour {t.Sid}, à refaire avec « Partager »", $"{t.Role.ToDisplay()} role for {t.Sid}, to redo with \"Share\""));
                    role = c.Role;
                }
            }
            var expires = c.Expires;
            if (f.Expires != t.Expires)
            {
                expires = c.Expires == f.Expires ? t.Expires : Earlier(c.Expires, t.Expires);
                // Jamais de prolongation automatique (date plus lointaine, ou fin d'accès retirée).
                if (c.Expires is { } ce && (expires is null || expires > ce))
                {
                    notReplayed.Add(T($"fin d'accès de {t.Sid} repoussée, à refaire avec « Partager »", $"access end of {t.Sid} postponed, to redo with \"Share\""));
                    expires = c.Expires;
                }
            }
            if (role.IsAdmin()) expires = null;
            if (role == c.Role && expires == c.Expires) continue;
            if (c.Expires is not null && role.IsAdmin()) continue; // un accès temporaire ne devient pas administrateur
            if (c.Role.CanWrite() && !role.CanWrite()) rotate = true;
            members[i] = c with { Role = role, Expires = expires };
            changed.Add(t.Sid);
        }
        if (tip.Owner.Sid != fork.Owner.Sid && current.Owner.Sid == fork.Owner.Sid)
            notReplayed.Add(T($"transmission de la propriété à {tip.Owner.Sid} (à refaire par le propriétaire)", $"ownership transfer to {tip.Owner.Sid} (to be redone by the owner)"));
        if (tip.Service != fork.Service || !FolderKeys.SameRecovery(tip.Recovery.Select(r => r.PublicKey), fork.Recovery.Select(r => r.PublicKey)))
            notReplayed.Add(T("clés de récupération (elles suivent la liste des services)", "recovery keys (they follow the service list)"));
        return new MergePlan(members, rotate, removed, added, changed, notReplayed);
    }

    private static Role Stricter(Role a, Role b) => Rank(a) <= Rank(b) ? a : b;
    private static int Rank(Role r) => r switch { Role.Reader => 0, Role.Writer => 1, Role.CoAdmin => 2, _ => 3 };
    private static DateTimeOffset? Earlier(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null ? a : a < b ? a : b;

    /// <summary>
    /// Nouvelle entrée qui refait la modification perdue (nouvelle version de clé si quelqu'un est retiré ou perd le droit
    /// d'écrire). Null si rien n'est à refaire. Réservé à un administrateur du journal actuel.
    /// </summary>
    public static (FolderKeyRecord Record, FolderKeyRing? Ring)? Apply(MergePlan plan, FolderKeyRecord current, FolderKeyRing ring,
        IMemberKeyProtector protector, SigningKey author)
    {
        if (plan.Empty) return null;
        if (plan.Rotate)
        {
            var (record, newRing) = FolderKeys.Rotate(current, ring, plan.Members, protector, author);
            return (record, newRing);
        }
        return (FolderKeys.Replace(current, ring, plan.Members, protector, author), null);
    }

    /// <summary>
    /// Versions de clé créées par la branche, ouvertes avec l'enveloppe du compte courant dans sa dernière entrée.
    /// À effacer après usage (<see cref="CryptographicOperations.ZeroMemory"/>).
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Le compte courant n'était pas membre de la branche.</exception>
    public static Dictionary<uint, byte[]> LostKeys(LostBranch branch, IMemberKeyProtector protector)
    {
        using var ring = FolderKeys.Unlock(branch.Tip, protector);
        var keys = new Dictionary<uint, byte[]>();
        for (var v = branch.ForkPoint.KeyVersion + 1; v <= branch.Tip.KeyVersion; v++)
            if (ring.ForVersion(v) is { } k) keys[v] = k.ToArray();
        return keys;
    }

    /// <summary>Range la branche réunie dans <c>journal-ecarte\&lt;date&gt;-reunie</c> (rien n'est effacé).</summary>
    public static void MarkMerged(LostBranch branch, string folder)
    {
        var dir = NewAside(folder, MergedSuffix);
        Directory.CreateDirectory(dir);
        foreach (var f in branch.Files.Where(File.Exists))
            File.Move(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: true);
    }

    /// <summary>Entrée mise de côté qui figure finalement dans le journal : plus rien à réunir.</summary>
    private static void MarkFile(string file)
    {
        try
        {
            var dir = Path.GetDirectoryName(file)!;
            var target = dir + "-dans-journal";
            Directory.CreateDirectory(target);
            File.Move(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
