using System.Text.Json;
using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Remote;
using Algosafe.Core.Sync;

namespace Algosafe.Mobile;

/// <summary>Stockage choisi sur le téléphone (le mot de passe est à part, dans le stockage sécurisé d'Android).</summary>
public sealed record StorageSettings(string Kind, string Address, string User, string? Domain = null);

/// <summary>Un dossier Algosafe trouvé dans la copie du stockage.</summary>
public sealed record PhoneFolder(string Path, string Name, Guid FolderId, Role? MyRole);

/// <summary>
/// État de l'application : identité du téléphone (sans domaine, protégée par le magasin de clés d'Android), stockage
/// distant et sa copie chiffrée dans les données privées de l'application, dossiers trouvés.
/// </summary>
public static class PhoneSession
{
    public static readonly ILocalKeyProtection Protection = new KeystoreProtection();
    private const string PasswordKey = "algosafe-stockage-mot-de-passe";

    public static string Data => FileSystem.AppDataDirectory;
    public static string IdentityPath => Path.Combine(Data, "identite-sans-domaine.json");
    public static string SettingsPath => Path.Combine(Data, "stockage.json");
    public static string MirrorRoot => Path.Combine(Data, "partage");
    public static string MirrorState => Path.Combine(Data, "stockage-etat.json");
    public static PinStore Pins => new(Path.Combine(Data, "epingles"));

    // ---------- Identité ----------

    public static PcIdentityFile? Identity => PcIdentityFile.Load(IdentityPath);

    /// <summary>Crée l'identité du téléphone ; renvoie le code papier à recopier (affiché une seule fois).</summary>
    public static string CreateIdentity(string name)
    {
        var (record, local, code) = OffDomainIdentity.Create(name, Protection);
        new PcIdentityFile(local, record).Save(IdentityPath);
        TryPublishIdentity();
        return code;
    }

    /// <summary>Retrouve une identité existante (créée sur un autre appareil) avec son code papier.</summary>
    public static void RestoreIdentity(IdentityRecord record, string code)
    {
        var local = OffDomainIdentity.Restore(record, code, Protection);
        new PcIdentityFile(local, record).Save(IdentityPath);
    }

    /// <summary>Annuaire du stockage : à côté des dossiers, ou à la racine de la copie.</summary>
    public static IdentityStore Directory(string? folder = null)
    {
        var path = folder is not null ? ShareLocator.Directory(folder, null, []) : null;
        return new IdentityStore(path ?? System.IO.Path.Combine(folder is null ? MirrorRoot : System.IO.Path.GetDirectoryName(folder)!, TechnicalFolders.Directory));
    }

    /// <summary>Publie la fiche publique dans l'annuaire du stockage (envoyée à la prochaine synchronisation).</summary>
    public static void TryPublishIdentity()
    {
        if (Identity is not { } id || !System.IO.Directory.Exists(MirrorRoot)) return;
        try
        {
            var store = Directory();
            if (store.Find(id.Public.Sid) is null) store.PublishOffDomain(id.Public);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static IdentityProtector OpenProtector(string folder)
    {
        var file = Identity ?? throw new InvalidOperationException("Créez d'abord l'identité de ce téléphone.");
        var own = OffDomainIdentity.Open(file.Local, Protection);
        return file.ProtectorFor(Directory(folder), own);
    }

    // ---------- Stockage ----------

    public static StorageSettings? Settings =>
        File.Exists(SettingsPath) ? JsonSerializer.Deserialize<StorageSettings>(File.ReadAllText(SettingsPath)) : null;

    public static async Task SaveSettingsAsync(StorageSettings settings, string password)
    {
        await SecureStorage.Default.SetAsync(PasswordKey, password);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings));
    }

    public static async Task<IRemoteStore> OpenStoreAsync(StorageSettings s, string? password = null)
    {
        password ??= await SecureStorage.Default.GetAsync(PasswordKey) ?? throw new InvalidOperationException("Mot de passe du stockage absent : enregistrez de nouveau le stockage.");
        return s.Kind switch
        {
            "webdav" => new WebDavStore(new Uri(s.Address), s.User, password),
            "smb" => await Task.Run(() => new Algosafe.Remote.Smb.SmbStore(Algosafe.Remote.Smb.SmbLocation.Parse(s.Address), s.Domain ?? "", s.User, password)),
            _ => throw new NotSupportedException($"Stockage « {s.Kind} » pas encore pris en charge sur ce téléphone."),
        };
    }

    /// <summary>Échange avec le stockage : reçoit les nouveautés, envoie ce qui a changé ici.</summary>
    public static async Task<MirrorResult> SyncAsync(CancellationToken ct = default)
    {
        var s = Settings ?? throw new InvalidOperationException("Choisissez d'abord un stockage.");
        var store = await OpenStoreAsync(s);
        try
        {
            var mirror = new RemoteMirror(store, MirrorRoot, MirrorState, DeviceInfo.Current.Model);
            var r = await Task.Run(() => mirror.SyncAsync(ct), ct);
            TryPublishIdentity();
            return r;
        }
        finally { (store as IDisposable)?.Dispose(); }
    }

    // ---------- Dossiers ----------

    /// <summary>Dossiers Algosafe de la copie, avec mon rôle (null : je n'en suis pas membre).</summary>
    public static List<PhoneFolder> Folders()
    {
        var found = new List<PhoneFolder>();
        if (!System.IO.Directory.Exists(MirrorRoot)) return found;
        var myId = Identity?.Public.Sid;
        foreach (var journalDir in System.IO.Directory.EnumerateDirectories(MirrorRoot, "journal", SearchOption.AllDirectories))
        {
            if (!string.Equals(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(journalDir)), FolderJournal.MetaDirectory, StringComparison.Ordinal)) continue;
            var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(journalDir)!)!;
            try
            {
                var journal = FolderJournal.Load(folder);
                var role = myId is null ? null : journal.Current.Member(myId)?.Role;
                found.Add(new PhoneFolder(folder, System.IO.Path.GetFileName(folder), journal.Current.FolderId, role));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException) { }
        }
        return found.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Ouvre un dossier dont le téléphone est membre (journal vérifié, première entrée épinglée).</summary>
    public static SecureFolder Open(PhoneFolder folder)
    {
        var protector = OpenProtector(folder.Path);
        return SecureFolder.Open(folder.Path, protector, Directory(folder.Path), Pins);
    }
}
