using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Fichier d'identité sans domaine de ce poste : les clés privées protégées sur le poste et la fiche publique
/// (republiée dans l'annuaire de chaque partage où la personne ouvre un dossier).
/// </summary>
public sealed record PcIdentityFile(LocalIdentity Local, IdentityRecord Public)
{
    public static PcIdentityFile? Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<PcIdentityFile>(File.ReadAllText(path), Json.Options) : null;

    /// <summary>Écrit le fichier (erreur s'il existe déjà, sauf <paramref name="replace"/> : une identité ne s'écrase pas par mégarde).</summary>
    public void Save(string path, bool replace = false)
    {
        if (Local.Id != Public.Sid) throw new InvalidDataException(T("Identité locale et fiche publique différentes.", "Local identity and public record differ."));
        if (!replace && File.Exists(path)) throw new InvalidOperationException(T("Une identité existe déjà sur ce poste pour ce compte.", "An identity already exists on this PC for this account."));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Protecteur pour l'annuaire <paramref name="store"/> ; republie la fiche si l'annuaire ne la connaît pas.</summary>
    public IdentityProtector ProtectorFor(IdentityStore store, OpenedIdentity own)
    {
        if (own.Id != Public.Sid) throw new InvalidDataException(T("Identité ouverte et fiche publique différentes.", "Opened identity and public record differ."));
        if (store.Find(Public.Sid) is null)
        {
            try { store.PublishOffDomain(Public); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // annuaire en lecture seule ou injoignable : on l'essaiera plus tard
        }
        return new IdentityProtector(null, store, own);
    }
}

/// <summary>
/// Identité de la personne sur ce poste : compte du domaine (DPAPI-NG) ou identité sans domaine (fichier local).
/// Dès qu'un fichier d'identité sans domaine existe pour ce compte Windows, c'est lui qui sert.
/// </summary>
[SupportedOSPlatform("windows")]
public static class PcIdentity
{
    /// <summary>%LOCALAPPDATA%\Algosafe\identite-sans-domaine.json (jamais sur le partage).</summary>
    public static string DefaultFile { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe", "identite-sans-domaine.json");

    /// <summary>%LOCALAPPDATA%\Algosafe\cle-post-quantique.json : clé post-quantique du compte du domaine (jamais sur le partage).</summary>
    public static string PostQuantumFile { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe", "cle-post-quantique.json");

    private static readonly object Gate = new();
    private static OpenedIdentity? _own;
    private static PcIdentityFile? _file;
    private static byte[]? _postQuantum;

    /// <summary>Identité sans domaine présente et mode sans domaine autorisé.</summary>
    public static bool HasOffDomainIdentity => OffDomainAllowed && File.Exists(DefaultFile);

    private const string PolicyKey = @"SOFTWARE\Policies\Algosafe", UserKey = @"Software\Algosafe", SettingValue = "SansDomaine";

    /// <summary>
    /// Mode sans domaine désactivé par une stratégie de l'organisation (HKLM\SOFTWARE\Policies\Algosafe, SansDomaine = 0) :
    /// l'utilisateur ne peut pas le réactiver.
    /// </summary>
    public static bool OffDomainForbiddenByPolicy => ReadSetting(Microsoft.Win32.Registry.LocalMachine, PolicyKey) == 0;

    /// <summary>
    /// Le mode sans domaine est-il autorisé ? Non si la stratégie l'interdit, ou si l'utilisateur l'a désactivé
    /// (HKCU\Software\Algosafe, SansDomaine = 0, réglé à l'installation ou par le menu de l'agent). Autorisé par défaut.
    /// Désactivé : pas de création d'identité sans domaine, pas d'ajout de personne sans domaine, et une identité déjà
    /// créée n'est plus utilisée (le fichier est gardé ; réactiver le mode la retrouve).
    /// </summary>
    public static bool OffDomainAllowed => !OffDomainForbiddenByPolicy
        && (Fleet.FleetCache.Read().OffDomain ?? ReadSetting(Microsoft.Win32.Registry.CurrentUser, UserKey) != 0);

    /// <summary>
    /// Réglage imposé (stratégie Windows, prioritaire, ou réglages du parc signés par un installateur) : l'utilisateur ne
    /// peut pas le changer. Null si l'utilisateur est libre.
    /// </summary>
    public static string? OffDomainImposedBy =>
        OffDomainForbiddenByPolicy ? T("votre organisation (stratégie Windows)", "your organization (Windows policy)")
        : Fleet.FleetCache.Read().OffDomain is not null ? T("l'installateur (réglages du parc)", "the installer (fleet settings)") : null;

    /// <summary>Active ou désactive le mode sans domaine pour ce compte (sans effet si la stratégie ou le parc l'impose).</summary>
    public static void SetOffDomainAllowed(bool allowed)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(UserKey);
        key.SetValue(SettingValue, allowed ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
        Forget();
    }

    /// <summary>Oublie l'identité ouverte (réglage changé) : elle sera relue au prochain usage.</summary>
    public static void Forget() { lock (Gate) { _own = null; _file = null; _postQuantum = null; } }

    private static int? ReadSetting(Microsoft.Win32.RegistryKey root, string path)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValue(SettingValue) is int v ? v : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    /// <summary>Protection locale d'après son nom noté dans le fichier.</summary>
    public static ILocalKeyProtection Protection(string kind) => kind switch
    {
        "compte-windows" => new WindowsAccountKeyProtection(),
        TpmKeyProtection.KindName => new TpmKeyProtection(),
        TpmKeyProtection.Sha256KindName => new TpmKeyProtection(oaepSha256: true),
        TpmEcdhKeyProtection.KindName => new TpmEcdhKeyProtection(),
        _ when kind.StartsWith(SmartCardKeyProtection.KindPrefix, StringComparison.Ordinal) => new SmartCardKeyProtection(kind[SmartCardKeyProtection.KindPrefix.Length..]),
        _ when kind.StartsWith(SmartCardKeyProtection.Sha256KindPrefix, StringComparison.Ordinal) => new SmartCardKeyProtection(kind[SmartCardKeyProtection.Sha256KindPrefix.Length..], oaepSha256: true),
        _ when kind.StartsWith(SmartCardEcdhKeyProtection.KindPrefix, StringComparison.Ordinal) => new SmartCardEcdhKeyProtection(kind[SmartCardEcdhKeyProtection.KindPrefix.Length..]),
        _ => throw new NotSupportedException(T($"Protection « {kind} » non disponible dans cette version d'Algosafe.", $"\"{kind}\" protection not available in this version of Algosafe.")),
    };

    /// <summary>Identité sans domaine ouverte (une seule fois par processus), ou null si ce poste n'en a pas.</summary>
    public static OpenedIdentity? Own()
    {
        lock (Gate)
        {
            if (!OffDomainAllowed) return null;
            if (_own is not null) return _own;
            var file = PcIdentityFile.Load(DefaultFile);
            if (file is null) return null;
            _own = OffDomainIdentity.Open(file.Local, Protection(file.Local.Protection));
            _file = file;
            UpgradeTpm(file);
            return _own;
        }
    }

    /// <summary>Changement automatique de protection fait à l'ouverture (« tpm → tpm-ecdh »), pour le journal de l'agent ; null sinon.</summary>
    public static string? ProtectionUpgraded { get; private set; }

    /// <summary>
    /// Revue du 12/12, F1 : une identité protégée par l'ancienne protection TPM (RSA OAEP-SHA1) passe à la plus moderne que la
    /// puce accepte (ECDH P-256, sinon OAEP-SHA256), sans saisie. Une clé de sécurité demande son code PIN : elle reste
    /// telle quelle, l'agent propose de la changer.
    /// </summary>
    private static void UpgradeTpm(PcIdentityFile file)
    {
        if (file.Local.Protection != TpmKeyProtection.KindName) return;
        try
        {
            var best = TpmKeyProtection.Best();
            if (best.Kind == TpmKeyProtection.KindName) return;
            ChangeProtection(best);
            ProtectionUpgraded = $"{TpmKeyProtection.KindName} → {best.Kind}";
        }
        catch (Exception e) when (e is CryptographicException or UnauthorizedAccessException or IOException or InvalidDataException) { } // réessayé au prochain démarrage
    }

    /// <summary>
    /// Protecteur des enveloppes pour un annuaire : identité sans domaine si ce poste en a une,
    /// sinon compte du domaine (qui peut lui aussi chiffrer pour les membres sans domaine de l'annuaire).
    /// </summary>
    public static IMemberKeyProtector For(IdentityStore store)
    {
        var own = Own();
        if (own is not null) return _file!.ProtectorFor(store, own);
        var domain = DpapiNgProtector.Create();
        var sid = domain.CurrentUserSid;
        var protector = new IdentityProtector(domain, store, null) { DomainPostQuantumKeySource = () => DomainPostQuantumKey(sid) };
        // Fiche disparue de l'annuaire (supprimé avec les dossiers) : remise depuis la copie du poste, comme la fiche sans domaine.
        try { store.RestoreOwnIfMissing(protector); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { } // réessayé à la prochaine ouverture
        return protector;
    }

    /// <summary>Fichier de clé post-quantique du compte du domaine sur ce poste, s'il existe et est bien le sien.</summary>
    public static LocalPostQuantumKey? LoadPostQuantum(string sid)
    {
        try
        {
            if (!File.Exists(PostQuantumFile)) return null;
            var local = JsonSerializer.Deserialize<LocalPostQuantumKey>(File.ReadAllText(PostQuantumFile), Json.Options);
            return local is not null && local.Sid == sid ? local : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Clé privée post-quantique du compte du domaine (ouverte une fois par processus), ou null.</summary>
    public static byte[]? DomainPostQuantumKey(string sid)
    {
        lock (Gate)
        {
            if (_postQuantum is not null) return _postQuantum;
            if (LoadPostQuantum(sid) is not { } local) return null;
            try { _postQuantum = DomainPostQuantum.Open(local, Protection(local.Protection)); }
            catch (Exception e) when (e is UnauthorizedAccessException or InvalidDataException or NotSupportedException or System.Security.Cryptography.CryptographicException) { return null; }
            return _postQuantum;
        }
    }

    /// <summary>Enregistre la clé post-quantique créée ou retrouvée pour le compte du domaine.</summary>
    public static void SavePostQuantum(LocalPostQuantumKey local)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PostQuantumFile)!);
            var tmp = PostQuantumFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(local, Json.Options));
            File.Move(tmp, PostQuantumFile, overwrite: true);
            _postQuantum = null;
        }
    }

    /// <summary>Enregistre une identité créée ou retrouvée sur ce poste.</summary>
    public static void Save(PcIdentityFile file)
    {
        if (!OffDomainAllowed) throw new InvalidOperationException(T("Le mode sans domaine est désactivé sur ce poste.", "No-domain mode is turned off on this PC."));
        lock (Gate)
        {
            file.Save(DefaultFile);
            _own = null; // pas de Dispose : un protecteur déjà remis peut encore la tenir
            _file = null;
        }
    }

    /// <summary>Fiche publique de l'identité sans domaine de ce poste (null s'il n'y en a pas ou si le mode est désactivé).</summary>
    public static IdentityRecord? OwnPublic => OffDomainAllowed ? PcIdentityFile.Load(DefaultFile)?.Public : null;

    /// <summary>Protection actuelle de l'identité sans domaine de ce poste (null s'il n'y en a pas).</summary>
    public static string? CurrentProtection => PcIdentityFile.Load(DefaultFile)?.Local.Protection;

    /// <summary>
    /// Change la protection des clés privées (compte Windows, TPM, clé de sécurité) sans changer d'identité.
    /// Le nouveau fichier est vérifié (rouvert avec la nouvelle protection) avant de remplacer l'ancien.
    /// </summary>
    public static void ChangeProtection(ILocalKeyProtection to)
    {
        lock (Gate)
        {
            var file = PcIdentityFile.Load(DefaultFile) ?? throw new InvalidOperationException(T("Pas d'identité sans domaine sur ce poste.", "No no-domain identity on this PC."));
            var moved = OffDomainIdentity.Reprotect(file.Local, Protection(file.Local.Protection), to);
            using (OffDomainIdentity.Open(moved, to)) { }
            var updated = file with { Local = moved };
            updated.Save(DefaultFile, replace: true);
            // Mêmes clés : l'identité déjà ouverte (et tenue par les dossiers ouverts) reste valable.
            if (_own is not null) _file = updated;
        }
    }

    /// <summary>Vrai si le poste est joint à un domaine Active Directory.</summary>
    public static bool IsDomainJoined()
    {
        if (NetGetJoinInformation(null, out var name, out var status) != 0) return false;
        NetApiBufferFree(name);
        return status == NetSetupDomainName;
    }

    private const int NetSetupDomainName = 3;

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
