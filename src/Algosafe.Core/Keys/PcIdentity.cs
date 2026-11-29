using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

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
        if (Local.Id != Public.Sid) throw new InvalidDataException("Identité locale et fiche publique différentes.");
        if (!replace && File.Exists(path)) throw new InvalidOperationException("Une identité existe déjà sur ce poste pour ce compte.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Protecteur pour l'annuaire <paramref name="store"/> ; republie la fiche si l'annuaire ne la connaît pas.</summary>
    public IdentityProtector ProtectorFor(IdentityStore store, OpenedIdentity own)
    {
        if (own.Id != Public.Sid) throw new InvalidDataException("Identité ouverte et fiche publique différentes.");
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

    private static readonly object Gate = new();
    private static OpenedIdentity? _own;
    private static PcIdentityFile? _file;

    public static bool HasOffDomainIdentity => File.Exists(DefaultFile);

    /// <summary>Protection locale d'après son nom noté dans le fichier.</summary>
    public static ILocalKeyProtection Protection(string kind) => kind switch
    {
        "compte-windows" => new WindowsAccountKeyProtection(),
        _ => throw new NotSupportedException($"Protection « {kind} » non disponible dans cette version d'Algosafe."),
    };

    /// <summary>Identité sans domaine ouverte (une seule fois par processus), ou null si ce poste n'en a pas.</summary>
    public static OpenedIdentity? Own()
    {
        lock (Gate)
        {
            if (_own is not null) return _own;
            var file = PcIdentityFile.Load(DefaultFile);
            if (file is null) return null;
            _own = OffDomainIdentity.Open(file.Local, Protection(file.Local.Protection));
            _file = file;
            return _own;
        }
    }

    /// <summary>
    /// Protecteur des enveloppes pour un annuaire : identité sans domaine si ce poste en a une,
    /// sinon compte du domaine (qui peut lui aussi chiffrer pour les membres sans domaine de l'annuaire).
    /// </summary>
    public static IMemberKeyProtector For(IdentityStore store)
    {
        var own = Own();
        if (own is not null) return _file!.ProtectorFor(store, own);
        return new IdentityProtector(DpapiNgProtector.Create(), store, null);
    }

    /// <summary>Enregistre une identité créée ou retrouvée sur ce poste.</summary>
    public static void Save(PcIdentityFile file)
    {
        lock (Gate)
        {
            file.Save(DefaultFile);
            _own?.Dispose();
            _own = null;
            _file = null;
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
