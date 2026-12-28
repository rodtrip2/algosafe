using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Licensing;
using Algosafe.Core.Services;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Fleet;

/// <summary>
/// Renvoi signé par un installateur, laissé dans l'ancien dossier des réglages du parc : le parc
/// <paramref name="Fingerprint"/> et les dossiers techniques placés à côté de lui sont maintenant dans
/// <paramref name="Parent"/>. Fichier à part : ni les réglages du parc ni l'annuaire ne changent de format, et une version
/// d'Algosafe antérieure à la 0.54.0 l'ignore.
/// </summary>
public sealed record FleetMoveNotice(int Format, string Fingerprint, string Parent, DateTimeOffset Timestamp, string SignerSid, byte[] Signature)
{
    public const int CurrentFormat = 1;

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json.Options);
    public byte[] SignedBytes() => Primitives.Concat("ALGS-parc-deplace-v1"u8.ToArray(), (this with { Signature = [] }).ToJson());
}

/// <summary>
/// Déplacement de l'annuaire et du parc (0.54.0). Les dossiers techniques sont copiés, la copie est relue et comparée,
/// puis un renvoi signé est laissé à l'ancien endroit. Rien n'y est supprimé : un poste éteint, ou resté dans une version
/// plus ancienne, continue de s'en servir. Les postes ne suivent un renvoi que s'il est signé par un installateur du parc
/// épinglé chez eux, et s'il mène au même parc (même première version).
/// </summary>
public static class FleetMove
{
    /// <summary>Hors du motif « ??????.json » des versions : les agents plus anciens ne le lisent pas.</summary>
    public const string NoticeName = "deplace-vers.json";

    /// <summary>Première version de l'agent qui suit un renvoi.</summary>
    public static readonly Version MinVersion = new(0, 54, 0);

    private static readonly string UpdatesName = Path.Combine("algosafe", "mises-a-jour");

    public static string UpdatesIn(string parent) => Path.Combine(parent, UpdatesName);

    /// <summary>Un renvoi est-il posé dans <paramref name="parent"/> ? Plus aucune version ne doit alors y être ajoutée.</summary>
    public static bool HasNotice(string parent) => File.Exists(Path.Combine(parent, FleetDirectory.DefaultName, NoticeName));

    /// <summary>Refuse d'ajouter une version à une liste signée restée à l'ancien endroit (les postes ne la verraient plus).</summary>
    internal static void RequireNotMoved(string listPath)
    {
        if (ParentOf(listPath) is { } parent && HasNotice(parent))
            throw new InvalidOperationException(T("L'annuaire et le parc ont été déplacés : ce poste passera au nouvel emplacement dans l'heure, ou au redémarrage d'Algosafe. Refaites alors cette modification.",
                "The directory and the fleet were moved: this PC will switch to the new location within the hour, or when Algosafe restarts. Make this change again then."));
    }

    /// <summary>Nouveau dossier parent indiqué par le renvoi de <paramref name="fleet"/> ; null s'il n'y en a pas.</summary>
    /// <exception cref="InvalidDataException">Renvoi illisible, d'un autre parc, ou non signé par un installateur.</exception>
    public static string? Target(FleetDirectory fleet)
    {
        var file = Path.Combine(fleet.Path, NoticeName);
        if (!File.Exists(file)) return null;
        FleetMoveNotice? notice;
        try { notice = JsonSerializer.Deserialize<FleetMoveNotice>(ShareLimits.ReadAllBytes(file, ShareLimits.IdentityRecord), Json.Options); }
        catch (JsonException) { notice = null; }
        if (notice is null || notice.Format != FleetMoveNotice.CurrentFormat || notice.Fingerprint != fleet.Fingerprint || notice.Signature is null
            || string.IsNullOrWhiteSpace(notice.Parent) || !Path.IsPathFullyQualified(notice.Parent)
            || notice.SignerSid is null || fleet.Current.Installer(notice.SignerSid) is not { } installer
            || !SigningPublicKey.Verify(installer.SigningKey, notice.SignedBytes(), notice.Signature))
            throw new InvalidDataException(T("Renvoi vers un nouvel emplacement non signé par un installateur de ce parc : ignoré.",
                "Pointer to a new location not signed by an installer of this fleet: ignored."));
        return notice.Parent;
    }

    /// <summary>
    /// Nouvel emplacement d'un dossier technique (annuaire, liste des services, réglages du parc) ou du dossier des mises à
    /// jour, si le parc épinglé placé à côté de lui a été déplacé. Null : pas de renvoi, renvoi refusé, ou nouvel emplacement
    /// injoignable ; l'ancien chemin reste alors utilisé.
    /// </summary>
    public static string? Resolve(string? path, PinStore pins, Action<string>? log = null)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\', '/');
            if (ParentOf(full) is not { } parent) return null;
            var name = Path.GetFileName(full);
            if (!TechnicalFolders.IsTechnical(name))
            {
                if (ParentOf(parent) is not { } above || !FleetRules.SamePath(full, UpdatesIn(above))) return null;
                (parent, name) = (above, UpdatesName);
            }
            if (!HasNotice(parent)) return null;
            if (FleetDirectory.LoadPinned(Path.Combine(parent, FleetDirectory.DefaultName), pins) is not { } old) return null;
            var end = old.FollowMoves(pins, log);
            if (FleetRules.SamePath(end.Path, old.Path)) return null;
            var moved = Path.Combine(ParentOf(end.Path)!, name);
            return Directory.Exists(moved) ? moved : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException or NotSupportedException)
        {
            log?.Invoke($"Nouvel emplacement de {path} pas suivi : {e.Message}");
            return null;
        }
    }

    /// <summary>Dossiers qui seront déplacés avec le parc, parmi ceux qui existent à côté de lui.</summary>
    public static IReadOnlyList<string> Folders(string parent) =>
        new[] { TechnicalFolders.Directory, ServiceDirectory.DefaultName, FleetDirectory.DefaultName, UpdatesName }
            .Where(n => Directory.Exists(Path.Combine(parent, n))).ToList();

    /// <summary>Le déplacement est-il possible ? Lève une erreur claire sinon, sans rien écrire.</summary>
    public static void Check(FleetDirectory fleet, string newParent)
    {
        var oldParent = ParentOf(fleet.Path)!;
        if (fleet.Current.MergedInto is not null) throw new InvalidOperationException(T("Ce parc est rattaché à un autre : il ne se déplace plus.", "This fleet is merged into another one: it can no longer be moved."));
        if (HasNotice(oldParent)) throw new InvalidOperationException(T("Ce parc a déjà été déplacé.", "This fleet was already moved."));
        if (!Directory.Exists(newParent)) throw new DirectoryNotFoundException(T("Dossier introuvable : ", "Folder not found: ") + newParent);
        if (FleetRules.SamePath(oldParent, newParent)) throw new InvalidOperationException(T("C'est déjà l'emplacement de l'annuaire et du parc.", "This is already the location of the directory and the fleet."));
        for (var d = Path.GetFullPath(newParent).TrimEnd('\\', '/'); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (TechnicalFolders.IsTechnical(Path.GetFileName(d)) || FolderJournal.Exists(d))
                throw new InvalidOperationException(T("Choisissez un dossier ordinaire du partage, pas un dossier chiffré ni un dossier technique d'Algosafe.", "Choose an ordinary folder of the share, not an encrypted folder or an Algosafe technical folder."));
        foreach (var name in new[] { TechnicalFolders.Directory, ServiceDirectory.DefaultName, FleetDirectory.DefaultName, UpdatesName })
        {
            var dir = Path.Combine(newParent, name);
            if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
                throw new InvalidOperationException(T($"« {name} » existe déjà dans ce dossier et n'est pas vide : choisissez un autre dossier.", $"\"{name}\" already exists in this folder and is not empty: choose another folder."));
        }
    }

    /// <summary>
    /// Copie, vérifie, puis laisse le renvoi signé. En cas d'échec avant le renvoi, ce qui a été copié est retiré et rien ne
    /// change pour les postes.
    /// </summary>
    /// <param name="prepare">Appelé une fois les dossiers créés, avant la copie : (ancien dossier parent, nouveau).</param>
    /// <param name="copied">Appelé après chaque fichier copié : (original, copie), pour les droits de son titulaire.</param>
    public static FleetDirectory Run(FleetDirectory fleet, string newParent, SigningKey key, string sid, Action<string, string>? prepare = null, Action<string, string>? copied = null)
    {
        if (fleet.Current.Installer(sid) is not { } me || !me.SigningKey.AsSpan().SequenceEqual(key.PublicKey))
            throw new UnauthorizedAccessException(T("Vous n'êtes pas installateur de ce parc.", "You are not an installer of this fleet."));
        newParent = Path.GetFullPath(newParent).TrimEnd('\\', '/');
        Check(fleet, newParent);
        var oldParent = ParentOf(Path.GetFullPath(fleet.Path))!;
        var folders = Folders(oldParent);
        var created = new List<string>();
        var target = Path.Combine(newParent, FleetDirectory.DefaultName);
        var noticeFile = Path.Combine(fleet.Path, NoticeName);
        bool noticed = false;
        try
        {
            foreach (var name in folders)
            {
                var dir = Path.Combine(newParent, name);
                Directory.CreateDirectory(dir);
                created.Add(dir); // absent ou vide jusqu'ici (Check) : à retirer en entier en cas d'échec
            }
            prepare?.Invoke(oldParent, newParent);
            CopyMissing(oldParent, newParent, folders, created, copied);
            RequireSameChains(oldParent, newParent);

            var notice = new FleetMoveNotice(FleetMoveNotice.CurrentFormat, fleet.Fingerprint, newParent, DateTimeOffset.UtcNow, sid, []);
            notice = notice with { Signature = key.Sign(notice.SignedBytes()) };
            var tmp = noticeFile + ".tmp";
            File.WriteAllBytes(tmp, notice.ToJson());
            File.Move(tmp, noticeFile);
            noticed = true;
            // Fichiers arrivés pendant la copie : le renvoi posé, plus aucun poste à jour n'ajoute de version à l'ancien endroit.
            CopyMissing(oldParent, newParent, folders, created, copied);
            RequireSameChains(oldParent, newParent);
            return FleetDirectory.Load(target);
        }
        catch
        {
            try
            {
                if (noticed) File.Delete(noticeFile);
                foreach (var path in Enumerable.Reverse(created))
                    if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                    else File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // restes sans effet : aucun poste n'y va
            throw;
        }
    }

    private static void CopyMissing(string oldParent, string newParent, IReadOnlyList<string> folders, List<string> created, Action<string, string>? copied)
    {
        foreach (var name in folders) CopyFolder(Path.Combine(oldParent, name), Path.Combine(newParent, name), copied);
        // Licence de l'établissement, déposée à côté du parc.
        foreach (var file in Directory.GetFiles(oldParent, "*" + LicenceFile.Extension))
        {
            var to = Path.Combine(newParent, Path.GetFileName(file));
            if (File.Exists(to)) continue;
            created.Add(to);
            CopyFile(file, to, copied);
        }
    }

    private static void CopyFolder(string from, string to, Action<string, string>? copied)
    {
        var info = new DirectoryInfo(from);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException(T($"{from} est un lien vers un autre emplacement : déplacement annulé.", $"{from} is a link to another location: move cancelled."));
        Directory.CreateDirectory(to);
        foreach (var file in info.GetFiles())
        {
            if (file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || file.Name == NoticeName) continue;
            var target = Path.Combine(to, file.Name);
            if (!File.Exists(target)) CopyFile(file.FullName, target, copied);
        }
        foreach (var dir in info.GetDirectories()) CopyFolder(dir.FullName, Path.Combine(to, dir.Name), copied);
    }

    /// <summary>Copie un fichier, puis le relit au nouvel endroit et le compare à l'original.</summary>
    private static void CopyFile(string from, string to, Action<string, string>? copied)
    {
        File.Copy(from, to, overwrite: false);
        if (!Hash(from).AsSpan().SequenceEqual(Hash(to)))
            throw new IOException(T($"La copie de {Path.GetFileName(from)} diffère de l'original : déplacement annulé.", $"The copy of {Path.GetFileName(from)} differs from the original: move cancelled."));
        copied?.Invoke(from, to);
    }

    private static byte[] Hash(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return System.Security.Cryptography.SHA256.HashData(s);
    }

    /// <summary>Réglages du parc et liste des services : signatures revérifiées et mêmes versions des deux côtés.</summary>
    private static void RequireSameChains(string oldParent, string newParent)
    {
        string Fleet(string p) => string.Join(' ', FleetDirectory.Load(Path.Combine(p, FleetDirectory.DefaultName)).Versions.Select(v => Convert.ToHexString(v.Hash())));
        string Services(string p) => Path.Combine(p, ServiceDirectory.DefaultName) is var s && ServiceDirectory.Exists(s)
            ? string.Join(' ', ServiceDirectory.Load(s).Versions.Select(v => Convert.ToHexString(v.Hash()))) : "";
        if (Fleet(oldParent) != Fleet(newParent) || Services(oldParent) != Services(newParent))
            throw new InvalidDataException(T("Les réglages copiés diffèrent des originaux : déplacement annulé.", "The copied settings differ from the originals: move cancelled."));
    }

    private static string? ParentOf(string path) => Path.GetDirectoryName(Path.GetFullPath(path).TrimEnd('\\', '/'));
}
