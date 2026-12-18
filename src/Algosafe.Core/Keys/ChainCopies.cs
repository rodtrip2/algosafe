using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Copies, gardées sur le poste avec les épingles, des entrées déjà vérifiées d'une chaîne signée rangée en fichiers
/// <c>000001.json</c>, <c>000002.json</c>… (journal de clés d'un dossier, liste des services, réglages du parc).
/// <para>
/// Un partage restauré depuis une sauvegarde plus ancienne n'a plus les dernières entrées : la marque de dernière entrée
/// (<see cref="PinStore.CheckLatest"/>) le refuse, à raison, puisqu'un membre retiré redeviendrait membre. Avec ces copies,
/// le poste remet lui-même les entrées manquantes : elles sont signées, la chaîne est revérifiée entièrement après coup,
/// et rien n'est remis si elle ne l'est pas. Un poste qui a vu les dernières entrées suffit à réparer le partage pour tous.
/// </para>
/// <para>
/// Si une entrée différente a été ajoutée sur le partage entre la restauration et la réparation, les deux chaînes
/// divergent : un administrateur choisit (<see cref="RestoreDiverged"/> ou <see cref="PinStore.ForgetLatest"/>).
/// </para>
/// </summary>
public static class ChainCopies
{
    public static string CopiesDirectory(PinStore pins, string name) => pins.PathOf(name + ".copies");

    private static string FileName(long sequence) => $"{sequence:D6}.json";

    /// <summary>Copie sur le poste les entrées vérifiées pas encore copiées (de 1 à <paramref name="count"/>).</summary>
    public static void Keep(PinStore pins, string name, string chainDir, int count)
    {
        var dir = CopiesDirectory(pins, name);
        try
        {
            Directory.CreateDirectory(dir);
            for (int i = 1; i <= count; i++)
            {
                var copy = Path.Combine(dir, FileName(i));
                if (File.Exists(copy)) continue;
                File.Copy(Path.Combine(chainDir, FileName(i)), copy + ".tmp", overwrite: true);
                File.Move(copy + ".tmp", copy, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // réessayé à la prochaine ouverture
    }

    /// <summary>Entrée <paramref name="sequence"/> copiée sur le poste (null si absente).</summary>
    public static byte[]? Copy(PinStore pins, string name, long sequence)
    {
        var p = Path.Combine(CopiesDirectory(pins, name), FileName(sequence));
        return File.Exists(p) ? File.ReadAllBytes(p) : null;
    }

    /// <summary>Les copies vont-elles jusqu'à la dernière entrée vérifiée sur ce poste ?</summary>
    public static bool CanRestore(PinStore pins, string name) =>
        pins.LatestSeen(name) is { } seen && Enumerable.Range(1, (int)seen).All(i => File.Exists(Path.Combine(CopiesDirectory(pins, name), FileName(i))));

    /// <summary>
    /// Charge une chaîne en remettant d'abord, si elle est plus courte que la dernière vérifiée sur ce poste, les entrées
    /// manquantes depuis les copies ; puis applique la marque de dernière entrée et complète les copies.
    /// </summary>
    /// <param name="loaded">Chaîne déjà chargée et vérifiée.</param>
    /// <param name="reload">Recharge et revérifie la chaîne depuis le partage.</param>
    /// <param name="repaired">Appelé avec le nombre d'entrées remises sur le partage.</param>
    /// <exception cref="InvalidDataException">Chaîne plus courte ou divergente, et réparation impossible.</exception>
    public static T LoadRepairing<T>(PinStore pins, string name, string chainDir, T loaded, Func<T> reload,
        Func<T, IReadOnlyList<byte[]>> hashes, Action<int>? repaired = null)
    {
        var chain = loaded;
        var h = hashes(chain);
        if (pins.LatestSeen(name) is { } seen && h.Count < seen && CanRestore(pins, name))
        {
            var written = new List<string>();
            try
            {
                for (long i = h.Count + 1; i <= seen; i++)
                {
                    var target = Path.Combine(chainDir, FileName(i));
                    // CreateNew : un autre poste qui répare en même temps, ou un administrateur qui écrit, n'est pas écrasé.
                    using (var fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                        fs.Write(Copy(pins, name, i)!);
                    written.Add(target);
                }
            }
            catch (IOException) { } // le partage a bougé entre-temps : la revérification tranche
            if (written.Count > 0)
            {
                try
                {
                    chain = reload();
                    h = hashes(chain);
                    pins.CheckLatest(name, h);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
                {
                    // La chaîne ne se recolle pas (entrée différente ajoutée depuis la restauration) : on retire ce qu'on a remis.
                    foreach (var f in written) { try { File.Delete(f); } catch (IOException) { } }
                    chain = reload();
                    h = hashes(chain);
                    written.Clear();
                }
                if (written.Count > 0) repaired?.Invoke(written.Count);
            }
        }
        pins.CheckLatest(name, h);
        Keep(pins, name, chainDir, h.Count);
        return chain;
    }

    /// <summary>Entrées du partage qui diffèrent de celles vérifiées sur ce poste (à partir de la première différence).</summary>
    public static IReadOnlyList<string> DivergentEntries(PinStore pins, string name, string chainDir)
    {
        var seen = pins.LatestSeen(name) ?? 0;
        var files = Directory.GetFiles(chainDir, "??????.json").Order(StringComparer.Ordinal).ToList();
        for (int i = 0; i < files.Count; i++)
        {
            var copy = Copy(pins, name, i + 1);
            if (i + 1 > seen || copy is null || !copy.AsSpan().SequenceEqual(File.ReadAllBytes(files[i])))
                return i + 1 > seen ? [] : files.Skip(i).ToList();
        }
        return [];
    }

    /// <summary>
    /// Décision d'un administrateur : remet sur le partage la chaîne vérifiée par ce poste. Les entrées du partage qui en
    /// diffèrent sont mises de côté dans <paramref name="asideDir"/> (rien n'est effacé) ; les modifications qu'elles portaient
    /// sont à refaire. Renvoie les fichiers mis de côté. Si la chaîne remise ne se vérifie pas, tout est remis comme avant.
    /// </summary>
    public static IReadOnlyList<string> RestoreDiverged(PinStore pins, string name, string chainDir, string asideDir, Action verify)
    {
        if (!CanRestore(pins, name)) throw new InvalidOperationException(T("Ce poste n'a pas de copie complète du journal.", "This PC has no complete copy of the journal."));
        var seen = pins.LatestSeen(name)!.Value;
        var divergent = DivergentEntries(pins, name, chainDir);
        Directory.CreateDirectory(asideDir);
        var moved = new List<(string From, string To)>();
        var written = new List<string>();
        try
        {
            foreach (var f in divergent)
            {
                var to = Path.Combine(asideDir, Path.GetFileName(f));
                File.Move(f, to);
                moved.Add((f, to));
            }
            for (long i = 1; i <= seen; i++)
            {
                var target = Path.Combine(chainDir, FileName(i));
                if (File.Exists(target)) continue;
                using (var fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write)) fs.Write(Copy(pins, name, i)!);
                written.Add(target);
            }
            verify();
        }
        catch
        {
            foreach (var f in written) { try { File.Delete(f); } catch (IOException) { } }
            foreach (var (from, to) in moved) { try { File.Move(to, from); } catch (IOException) { } }
            throw;
        }
        return moved.Select(m => m.To).ToList();
    }
    // ---------- Chaîne supprimée ou déplacée sur le partage (0.20.0) ----------

    /// <summary>Copie complète d'une chaîne gardée par ce poste : nom de son épingle, première entrée épinglée, entrées copiées.</summary>
    public sealed record Saved(string Name, byte[] Genesis, int Count, byte[] Last, DateTime CopiedAt);

    /// <summary>
    /// Chaînes dont ce poste garde une copie (épingles <paramref name="prefix"/>*), une par première entrée (la plus longue),
    /// pour remettre sur le partage une liste ou des réglages supprimés avec les dossiers.
    /// </summary>
    public static IReadOnlyList<Saved> SavedChains(PinStore pins, string prefix)
    {
        var found = new List<Saved>();
        foreach (var dir in pins.FindDirectories(prefix + "*.copies"))
        {
            try
            {
                var name = Path.GetFileName(dir)[..^".copies".Length];
                if (pins.GetNamed(name) is not { } genesis) continue;
                int n = 0;
                while (File.Exists(Path.Combine(dir, FileName(n + 1)))) n++;
                if (n == 0) continue;
                var last = Path.Combine(dir, FileName(n));
                found.Add(new Saved(name, genesis, n, File.ReadAllBytes(last), File.GetLastWriteTimeUtc(last)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { }
        }
        return found.GroupBy(f => Convert.ToHexString(f.Genesis))
                    .Select(g => g.OrderByDescending(f => f.Count).ThenByDescending(f => f.CopiedAt).First())
                    .OrderByDescending(f => f.CopiedAt).ToList();
    }

    /// <summary>
    /// Place de <paramref name="saved"/> à l'emplacement d'épingle <paramref name="name"/> : 1 si c'est la chaîne que ce poste
    /// y a vue, -1 si ce poste y a vu une autre chaîne (la remettre là serait refusé), 0 si rien n'y a été vu.
    /// </summary>
    public static int Fits(PinStore pins, Saved saved, string name) =>
        pins.GetNamed(name) is not { } pinned ? 0 : pinned.AsSpan().SequenceEqual(saved.Genesis) ? 1 : -1;

    /// <summary>
    /// Chaîne trouvée sous un nom d'épingle inconnu (<paramref name="name"/>) mais dont la première entrée est celle d'une chaîne
    /// déjà épinglée ici (<paramref name="prefix"/>*) : c'est la même, déplacée ou remise ailleurs. Elle est épinglée sous ce nom
    /// avec la mémoire de l'autre (dernière entrée vue, copies), pour qu'une copie plus ancienne reste refusée.
    /// </summary>
    public static bool Adopt(PinStore pins, string prefix, string name, byte[] genesis)
    {
        if (pins.GetNamed(name) is { } own) return own.AsSpan().SequenceEqual(genesis);
        foreach (var pin in pins.Find(prefix + "*.pin"))
        {
            var other = Path.GetFileNameWithoutExtension(pin);
            if (other == name || pins.GetNamed(other) is not { } hash || !hash.AsSpan().SequenceEqual(genesis)) continue;
            pins.CopyMemory(other, name);
            pins.SetNamed(name, genesis);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Remet dans <paramref name="chainDir"/> (vide) toutes les entrées copiées de la chaîne <paramref name="saved"/>, puis
    /// <paramref name="verify"/> la revérifie depuis la première ; rien ne reste écrit si elle ne se vérifie pas. La chaîne est
    /// épinglée sous <paramref name="newName"/>, avec la mémoire de l'ancien emplacement.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Une chaîne existe déjà là, ou ce poste a épinglé à cet emplacement une AUTRE chaîne (première entrée différente) :
    /// la remettre ici la ferait refuser par ce poste et par tous ceux qui ont vu la chaîne d'origine (0.50.2).
    /// </exception>
    public static void RestoreChain(PinStore pins, Saved saved, string chainDir, string newName, Action verify)
    {
        if (pins.GetNamed(newName) is { } pinnedHere && !pinnedHere.AsSpan().SequenceEqual(saved.Genesis))
            throw new InvalidOperationException(T("Ce poste a vu une autre liste (ou d'autres réglages) à cet emplacement : seule celle-là peut y être remise. Choisissez sa copie, ou remettez celle-ci ailleurs.",
                                                  "This PC saw another list (or other settings) at this location: only that one can be put back there. Choose its copy, or put this one back elsewhere."));
        if (File.Exists(Path.Combine(chainDir, FileName(1)))) throw new InvalidOperationException(T("Une chaîne existe déjà à cet emplacement.", "A chain already exists at this location."));
        Directory.CreateDirectory(chainDir);
        var written = new List<string>();
        try
        {
            for (long i = 1; Copy(pins, saved.Name, i) is { } bytes; i++)
            {
                var target = Path.Combine(chainDir, FileName(i));
                using (var fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write)) fs.Write(bytes);
                written.Add(target);
            }
            verify();
            if (newName != saved.Name)
            {
                pins.CopyMemory(saved.Name, newName);
                pins.SetNamed(newName, saved.Genesis);
            }
        }
        catch
        {
            foreach (var f in written) { try { File.Delete(f); } catch (IOException) { } }
            throw;
        }
    }
}
