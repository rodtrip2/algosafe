using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;

namespace Algosafe.Core.Fleet;

/// <summary>
/// Réglages imposés aux agents. Chaque champ à null laisse l'utilisateur libre ; une valeur l'impose
/// (la case correspondante est grisée dans l'agent).
/// </summary>
public sealed record FleetSettings(
    bool? OffDomain = null,
    bool? OfflineAllowed = null,
    int? MaxOfflineDays = null,
    bool? Paranoid = null,
    bool? AutoUpdate = null)
{
    public static readonly FleetSettings None = new();

    /// <summary>Superpose <paramref name="over"/> : ses valeurs non nulles remplacent les miennes.</summary>
    public FleetSettings With(FleetSettings over) => new(
        over.OffDomain ?? OffDomain, over.OfflineAllowed ?? OfflineAllowed, over.MaxOfflineDays ?? MaxOfflineDays,
        over.Paranoid ?? Paranoid, over.AutoUpdate ?? AutoUpdate);

    public bool IsEmpty => this == None;

    /// <summary>Description lisible (journal, fenêtre, outil en ligne de commande).</summary>
    public string Describe() => DescribeIn(Text.Lang.English);

    /// <summary>Description dans une langue donnée (les changements signés sont décrits en français).</summary>
    public string DescribeIn(bool english)
    {
        string T(string fr, string en) => english ? en : fr;
        var parts = new List<string>();
        if (OffDomain is { } o) parts.Add(o ? T("sans domaine autorisé", "no-domain allowed") : T("sans domaine interdit", "no-domain forbidden"));
        if (OfflineAllowed is { } h) parts.Add(h ? T("hors ligne autorisé", "offline allowed") : T("hors ligne interdit", "offline forbidden"));
        if (MaxOfflineDays is { } d) parts.Add(T($"durée hors ligne {d} jours au plus", $"offline for {d} days at most"));
        if (Paranoid is { } p) parts.Add(p ? T("mode parano imposé", "paranoid mode enforced") : T("mode parano interdit", "paranoid mode forbidden"));
        if (AutoUpdate is { } u) parts.Add(u ? T("mises à jour automatiques oui", "automatic updates on") : T("mises à jour automatiques non", "automatic updates off"));
        return parts.Count == 0 ? T("aucun réglage imposé", "no enforced setting") : string.Join(", ", parts);
    }
}

/// <summary>Emplacement et empreinte complète (première version) d'un parc.</summary>
public sealed record FleetLink(string Path, string Fingerprint);

/// <summary>Un installateur : compte du domaine ou identité sans domaine, avec sa clé de signature.</summary>
public sealed record FleetInstaller(string Sid, string Name, byte[] SigningKey);

/// <summary>Exception pour certaines personnes (comptes du domaine ou identités K-) : remplace les réglages du parc.</summary>
public sealed record FleetException(string Label, IReadOnlyList<string> Sids, FleetSettings Settings);

/// <summary>
/// Une version des réglages du parc, dans <c>.algosafe-parc/NNNNNN.json</c> à côté des dossiers. Signée par un
/// installateur de la version précédente (la première, par le premier installateur). L'installateur ne reçoit aucun accès
/// aux dossiers : il règle le comportement des agents et valide les mises à jour.
/// </summary>
public sealed record FleetRecord(
    int Format,
    long Sequence,
    IReadOnlyList<FleetInstaller> Installers,
    FleetSettings Settings,
    IReadOnlyList<FleetException> Exceptions,
    string Change,
    byte[]? PreviousHash,
    DateTimeOffset Timestamp,
    string SignerSid,
    byte[] Signature)
{
    /// <summary>
    /// Parc rattaché à un autre (dernière version, plus aucune après) : les postes qui suivaient ce parc passent d'eux-mêmes
    /// au parc indiqué, après avoir vérifié son empreinte complète. Absent des versions ordinaires (format inchangé).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FleetLink? MergedInto { get; init; }

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json.Options);
    public static FleetRecord FromJson(byte[] json) =>
        JsonSerializer.Deserialize<FleetRecord>(json, Json.Options) ?? throw new InvalidDataException("Réglages du parc vides.");
    public byte[] SignedBytes() => Primitives.Concat("ALGS-parc-v1"u8.ToArray(), (this with { Signature = [] }).ToJson());
    public byte[] Hash() => Primitives.Sha256(ToJson());

    public FleetInstaller? Installer(string sid) => Installers.FirstOrDefault(i => i.Sid == sid);

    /// <summary>Réglages qui s'appliquent à cette personne : ceux du parc, puis ses exceptions dans l'ordre.</summary>
    public FleetSettings For(string? sid) =>
        Exceptions.Where(e => sid is not null && e.Sids.Contains(sid)).Aggregate(Settings, (s, e) => s.With(e.Settings));
}

public static class FleetRules
{
    public const int CurrentFormat = 1;
    public static readonly int[] OfflineDayChoices = [7, 14, 30];

    public static FleetRecord Create(SigningKey key, string sid, string name) =>
        Sign(new FleetRecord(CurrentFormat, 1, [new FleetInstaller(sid, name, key.PublicKey)], FleetSettings.None, [],
            "Création des réglages du parc", null, DateTimeOffset.UtcNow, sid, []), sid, key);

    /// <summary>Version suivante, signée par un installateur de la version courante.</summary>
    public static FleetRecord Next(FleetRecord current, string change, SigningKey key, string sid, Func<FleetRecord, FleetRecord> edit)
    {
        var me = current.Installer(sid) ?? throw new UnauthorizedAccessException("Vous n'êtes pas installateur de ce parc.");
        if (!me.SigningKey.AsSpan().SequenceEqual(key.PublicKey)) throw new UnauthorizedAccessException("Votre clé de signature n'est pas celle notée pour vous dans les réglages du parc.");
        var next = edit(current) with
        {
            Format = CurrentFormat, Sequence = current.Sequence + 1, PreviousHash = current.Hash(), Timestamp = DateTimeOffset.UtcNow, Change = change,
        };
        CheckShape(next);
        return Sign(next, sid, key);
    }

    public static FleetRecord SetSettings(FleetRecord current, FleetSettings settings, SigningKey key, string sid) =>
        Next(current, "Réglages du parc : " + settings.DescribeIn(false), key, sid, c => c with { Settings = settings });

    public static FleetRecord SetException(FleetRecord current, string label, IReadOnlyList<string> sids, FleetSettings settings, SigningKey key, string sid)
    {
        if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException("Nom de l'exception vide.");
        var others = current.Exceptions.Where(e => !string.Equals(e.Label, label.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (sids.Count > 0) others.Add(new FleetException(label.Trim(), sids.Distinct().ToList(), settings));
        return Next(current, sids.Count == 0 ? $"Exception « {label} » retirée" : $"Exception « {label} » : {settings.DescribeIn(false)}", key, sid,
            c => c with { Exceptions = others });
    }

    public static FleetRecord AddInstaller(FleetRecord current, FleetInstaller installer, SigningKey key, string sid)
    {
        if (current.Installer(installer.Sid) is not null) throw new InvalidOperationException($"{installer.Name} est déjà installateur.");
        return Next(current, $"Installateur ajouté : {installer.Name}", key, sid, c => c with { Installers = c.Installers.Append(installer).ToList() });
    }

    /// <summary>
    /// Installateur trouvé dans l'annuaire, après vérification de l'empreinte lue de vive voix par la personne
    /// (8 caractères au moins), comme pour l'ajout d'un membre à un dossier.
    /// </summary>
    public static FleetInstaller InstallerFromStore(IdentityStore store, string sid, string name, string spokenFingerprint)
    {
        var record = store.Find(sid) ?? throw new InvalidOperationException("Cette personne n'a pas encore de clé Algosafe : elle doit d'abord ouvrir « Mon empreinte » dans son agent.");
        if (!FolderAccess.FingerprintMatches(record.PublicKey, spokenFingerprint))
            throw new InvalidDataException("L'empreinte lue ne correspond pas à la clé de cette personne dans l'annuaire.");
        return new FleetInstaller(sid, record.Name ?? name, record.PublicKey);
    }

    /// <summary>
    /// Rattache ce parc à un autre : dernière version, qui garde les réglages actuels (appliqués tant que l'autre parc est
    /// injoignable). <paramref name="spokenFingerprint"/> est l'empreinte donnée par un installateur de l'autre parc
    /// (16 caractères au moins) : elle est vérifiée sur le parc trouvé à cet emplacement, et notée en entier.
    /// </summary>
    public static FleetRecord MergeInto(FleetDirectory current, FleetDirectory target, string spokenFingerprint, SigningKey key, string sid)
    {
        var expected = spokenFingerprint.Replace(" ", "").Replace("-", "").ToUpperInvariant();
        if (expected.Length < 16) throw new ArgumentException("Empreinte trop courte : recopiez au moins 16 caractères.");
        if (!target.Fingerprint.StartsWith(expected, StringComparison.Ordinal))
            throw new InvalidDataException("Le parc trouvé à cet emplacement ne correspond pas à l'empreinte donnée.");
        if (target.Fingerprint == current.Fingerprint || SamePath(target.Path, current.Path))
            throw new ArgumentException("Un parc ne peut pas être rattaché à lui-même.");
        if (target.Current.MergedInto is not null) throw new InvalidOperationException("Ce parc est lui-même rattaché à un autre : rattachez-vous directement au parc final.");
        return Next(current.Current, $"Parc rattaché à {target.Path}", key, sid, c => c with { MergedInto = new FleetLink(target.Path, target.Fingerprint) });
    }

    /// <summary>Exceptions d'un parc rattaché, reprises sous un nom distinct (« … (ancien parc) » si le nom existe déjà).</summary>
    public static FleetRecord ImportExceptions(FleetRecord current, FleetRecord merged, SigningKey key, string sid)
    {
        if (merged.Exceptions.Count == 0) throw new InvalidOperationException("Le parc rattaché n'a aucune exception à reprendre.");
        return Next(current, $"{merged.Exceptions.Count} exception(s) reprise(s) d'un parc rattaché", key, sid, c =>
        {
            var list = c.Exceptions.ToList();
            foreach (var e in merged.Exceptions)
            {
                var name = e.Label;
                while (list.Any(x => string.Equals(x.Label, name, StringComparison.OrdinalIgnoreCase))) name += " (ancien parc)";
                list.Add(e with { Label = name });
            }
            return c with { Exceptions = list };
        });
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('\\', '/'), System.IO.Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    public static FleetRecord RemoveInstaller(FleetRecord current, string removed, SigningKey key, string sid)
    {
        var who = current.Installer(removed) ?? throw new ArgumentException("Cette personne n'est pas installateur.");
        return Next(current, $"Installateur retiré : {who.Name}", key, sid, c => c with { Installers = c.Installers.Where(i => i.Sid != removed).ToList() });
    }

    private static FleetRecord Sign(FleetRecord r, string sid, SigningKey key)
    {
        var unsigned = r with { SignerSid = sid, Signature = [] };
        return unsigned with { Signature = key.Sign(unsigned.SignedBytes()) };
    }

    public static void VerifyGenesis(FleetRecord first)
    {
        Require(first.Format == CurrentFormat, "Format des réglages du parc non pris en charge.");
        Require(first.Sequence == 1 && first.PreviousHash is null, "Première version des réglages du parc invalide.");
        CheckShape(first);
        Require(SignedBy(first, first), "La première version des réglages du parc doit être signée par un de ses installateurs.");
    }

    public static void VerifySuccessor(FleetRecord previous, FleetRecord next)
    {
        Require(previous.MergedInto is null, "Ce parc a été rattaché à un autre : il n'accepte plus de nouvelle version.");
        Require(next.Format == CurrentFormat, "Format des réglages du parc non pris en charge.");
        Require(next.Sequence == previous.Sequence + 1, "Numéro de version inattendu dans les réglages du parc.");
        Require(next.PreviousHash is not null && next.PreviousHash.AsSpan().SequenceEqual(previous.Hash()),
            "La version ne cite pas la précédente : réglages du parc falsifiés ou incomplets.");
        CheckShape(next);
        Require(SignedBy(next, previous), "Réglages du parc signés par quelqu'un qui n'est pas installateur.");
    }

    /// <summary>Signature valide d'un installateur de <paramref name="authority"/>.</summary>
    private static bool SignedBy(FleetRecord r, FleetRecord authority) =>
        authority.Installer(r.SignerSid) is { } i && SigningPublicKey.Verify(i.SigningKey, r.SignedBytes(), r.Signature);

    private static void CheckShape(FleetRecord r)
    {
        Require(r.Installers.Count > 0, "Il faut au moins un installateur.");
        Require(r.MergedInto is null || (r.MergedInto.Fingerprint.Length == 64 && r.MergedInto.Fingerprint.All(char.IsAsciiHexDigitUpper)),
            "Rattachement : empreinte complète attendue.");
        Require(r.Installers.Select(i => i.Sid).Distinct().Count() == r.Installers.Count, "Installateur en double.");
        Require(r.Exceptions.Select(e => e.Label.ToUpperInvariant()).Distinct().Count() == r.Exceptions.Count, "Exception en double.");
        foreach (var s in r.Exceptions.Select(e => e.Settings).Prepend(r.Settings))
            Require(s.MaxOfflineDays is null || OfflineDayChoices.Contains(s.MaxOfflineDays.Value), "Durée hors ligne maximale : 7, 14 ou 30 jours.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}

/// <summary>
/// Les réglages du parc sur le partage : toutes les versions, vérifiées depuis la première. Contrairement à la liste des
/// services, ils ne sont jamais épinglés à la première ouverture : un installateur peut faire installer un programme,
/// donc le poste ne les suit que si leur empreinte a été épinglée explicitement (installation, « Réglages… », ou création).
/// </summary>
public sealed class FleetDirectory
{
    public const string DefaultName = ".algosafe-parc";
    private readonly List<FleetRecord> _versions;

    private FleetDirectory(string path, List<FleetRecord> versions) { Path = path; _versions = versions; }

    public string Path { get; }
    public IReadOnlyList<FleetRecord> Versions => _versions;
    public FleetRecord Current => _versions[^1];
    public string Fingerprint => Convert.ToHexString(_versions[0].Hash());

    public static bool Exists(string path) => File.Exists(System.IO.Path.Combine(path, FileName(1)));

    public static FleetDirectory Create(string path, FleetRecord genesis, PinStore pins)
    {
        FleetRules.VerifyGenesis(genesis);
        if (Exists(path)) throw new InvalidOperationException("Des réglages du parc existent déjà à cet emplacement.");
        Directory.CreateDirectory(path);
        Write(path, genesis);
        pins.SetNamed(PinName(path), genesis.Hash());
        return new FleetDirectory(path, [genesis]);
    }

    public static FleetDirectory Load(string path)
    {
        if (!Exists(path)) throw new DirectoryNotFoundException("Pas de réglages du parc à cet emplacement : " + path);
        var files = Directory.GetFiles(path, "??????.json").Order(StringComparer.Ordinal).ToList();
        var versions = new List<FleetRecord>();
        for (int i = 0; i < files.Count; i++)
        {
            if (System.IO.Path.GetFileName(files[i]) != FileName(i + 1)) throw new InvalidDataException($"Version {i + 1} manquante dans les réglages du parc.");
            var r = FleetRecord.FromJson(File.ReadAllBytes(files[i]));
            if (i == 0) FleetRules.VerifyGenesis(r); else FleetRules.VerifySuccessor(versions[^1], r);
            versions.Add(r);
        }
        return new FleetDirectory(path, versions);
    }

    /// <summary>Réglages épinglés sur ce poste, ou null s'ils n'existent pas ou ne sont pas épinglés (erreur s'ils diffèrent de l'épingle).</summary>
    public static FleetDirectory? LoadPinned(string path, PinStore pins)
    {
        var pinned = pins.GetNamed(PinName(path));
        if (pinned is null || !Exists(path)) return null;
        var d = Load(path);
        if (!d.Versions[0].Hash().AsSpan().SequenceEqual(pinned))
            throw new InvalidDataException("Les réglages du parc ne correspondent pas à ceux épinglés sur ce poste.");
        return d;
    }

    /// <summary>Épingle les réglages avec l'empreinte donnée par l'installateur (16 caractères au moins).</summary>
    public static FleetDirectory PinExplicit(string path, PinStore pins, string fingerprint)
    {
        var expected = fingerprint.Replace(" ", "").Replace("-", "").ToUpperInvariant();
        if (expected.Length < 16) throw new ArgumentException("Empreinte trop courte : recopiez au moins 16 caractères.");
        var d = Load(path);
        if (!d.Fingerprint.StartsWith(expected, StringComparison.Ordinal))
            throw new InvalidDataException("Ces réglages du parc ne correspondent pas à l'empreinte donnée : ils ne sont pas épinglés.");
        if (pins.GetNamed(PinName(path)) is { } already && !already.AsSpan().SequenceEqual(d.Versions[0].Hash()))
            throw new InvalidDataException("D'autres réglages du parc sont déjà épinglés sur ce poste pour cet emplacement.");
        pins.SetNamed(PinName(path), d.Versions[0].Hash());
        return d;
    }

    /// <summary>
    /// Suit les rattachements : un parc épinglé rattaché à un autre fait épingler l'autre (empreinte complète signée par un
    /// installateur du premier), et ainsi de suite. Parc cible injoignable ou invalide : on reste sur le dernier parc
    /// lisible, dont les réglages continuent de s'appliquer.
    /// </summary>
    public FleetDirectory FollowMerges(PinStore pins, Action<string>? log = null)
    {
        var d = this;
        for (int hops = 0; hops < 5 && d.Current.MergedInto is { } m; hops++)
        {
            try
            {
                var target = Load(m.Path);
                if (target.Fingerprint != m.Fingerprint) { log?.Invoke($"Parc cible {m.Path} différent de l'empreinte du rattachement : ignoré."); return d; }
                if (pins.GetNamed(PinName(m.Path)) is { } already && !already.AsSpan().SequenceEqual(target.Versions[0].Hash()))
                { log?.Invoke($"Un autre parc est déjà épinglé à {m.Path} : rattachement ignoré."); return d; }
                pins.SetNamed(PinName(m.Path), target.Versions[0].Hash());
                d = target;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                log?.Invoke($"Parc cible {m.Path} injoignable ou invalide ({e.Message}) : réglages du parc rattaché gardés.");
                return d;
            }
        }
        return d;
    }

    public static bool IsPinned(string path, PinStore pins) => pins.GetNamed(PinName(path)) is not null;

    public static string PinName(string path) =>
        "parc-" + Convert.ToHexString(Primitives.Sha256(System.Text.Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path).TrimEnd('\\', '/').ToUpperInvariant())))[..16];

    public void Append(FleetRecord next)
    {
        FleetRules.VerifySuccessor(Current, next);
        Write(Path, next);
        _versions.Add(next);
    }

    private static string FileName(long sequence) => $"{sequence:D6}.json";

    private static void Write(string path, FleetRecord r)
    {
        using var fs = new FileStream(System.IO.Path.Combine(path, FileName(r.Sequence)), FileMode.CreateNew, FileAccess.Write);
        fs.Write(r.ToJson());
    }
}

/// <summary>
/// Réglages du parc qui s'appliquent à cette personne sur ce poste, gardés dans %LOCALAPPDATA%\Algosafe\parc.json par
/// l'agent : ils restent appliqués sans partage, et l'outil en ligne de commande les respecte aussi.
/// </summary>
public static class FleetCache
{
    public static string DefaultFile { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe", "parc.json");

    public static FleetSettings Read(string? path = null)
    {
        try
        {
            path ??= DefaultFile;
            return File.Exists(path) ? JsonSerializer.Deserialize<FleetSettings>(File.ReadAllText(path), Json.Options) ?? FleetSettings.None : FleetSettings.None;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return FleetSettings.None; }
    }

    public static void Write(FleetSettings settings, string? path = null)
    {
        path ??= DefaultFile;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }
}
