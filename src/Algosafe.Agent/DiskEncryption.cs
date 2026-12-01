namespace Algosafe.Agent;

/// <summary>
/// Chiffrement du disque d'un dossier local (audit du 30/11, E4) : les copies en clair gardées hors ligne ne sont
/// protégées, en cas de vol du poste, que par BitLocker. Sans BitLocker actif sur le disque, « Disponible hors ligne »
/// passe en mode parano (copie chiffrée par Algosafe, rien en clair gardé).
/// <para>
/// Lu par la propriété du Shell <c>System.Volume.BitLockerProtection</c>, qui ne demande pas de droits d'administrateur
/// (contrairement à WMI Win32_EncryptableVolume) : 1 = activé, 2 = désactivé, 3 = chiffrement en cours,
/// 4 = déchiffrement en cours, 5 = suspendu, 6 = activé et verrouillé ; vide si le disque ne gère pas BitLocker.
/// Seuls 1 et 6 comptent comme protégés : pendant un chiffrement, une partie du disque est encore en clair, et un
/// BitLocker suspendu laisse sa clé en clair sur le disque.
/// </para>
/// </summary>
public static class DiskEncryption
{
    private static readonly Dictionary<string, bool> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Essais seulement : réponse imposée à la place de l'état réel du disque.</summary>
    internal static Func<string, bool>? TestOverride { get; set; }

    /// <summary>Le disque de <paramref name="path"/> est-il protégé par BitLocker ? (en cas de doute : non)</summary>
    public static bool IsProtected(string path, Action<string>? log = null)
    {
        if (TestOverride is { } forced) return forced(path);
        string root;
        try { root = Path.GetPathRoot(Path.GetFullPath(path)) ?? ""; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        if (root.Length == 0 || root.StartsWith(@"\\", StringComparison.Ordinal)) return false; // chemin réseau : pas un disque du poste
        lock (Cache) if (Cache.TryGetValue(root, out var known)) return known;
        int? status = Read(root, out var error);
        bool ok = status is 1 or 6;
        log?.Invoke(status is { } s
            ? $"BitLocker sur {root} : {Describe(s)}{(ok ? "" : " → copies hors ligne en mode parano")}"
            : $"BitLocker sur {root} : état inconnu{(error is null ? "" : " (" + error + ")")} → copies hors ligne en mode parano");
        lock (Cache) Cache[root] = ok;
        return ok;
    }

    /// <summary>Oublie les états lus (par exemple après l'activation de BitLocker par l'utilisateur).</summary>
    public static void Forget() { lock (Cache) Cache.Clear(); }

    private static string Describe(int s) => s switch
    {
        1 => "activé", 2 => "désactivé", 3 => "chiffrement en cours", 4 => "déchiffrement en cours", 5 => "suspendu", 6 => "activé (verrouillé)", _ => $"état {s}",
    };

    private static int? Read(string root, out string? error)
    {
        int? result = null;
        string? err = null;
        // Le Shell est un objet COM à cloisonnement unique : lu sur un fil STA à part, avec un délai.
        var t = new Thread(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type is null) { err = "Shell indisponible"; return; }
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic? folder = shell.NameSpace(root.TrimEnd('\\'));
                if (folder is null) { err = "disque introuvable"; return; }
                object? v = folder.Self.ExtendedProperty("System.Volume.BitLockerProtection");
                result = v is null ? null : Convert.ToInt32(v);
                if (v is null) err = "disque sans BitLocker";
            }
            catch (Exception ex) { err = ex.GetType().Name; }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(Timeout)) err = "délai dépassé";
        error = err;
        return result;
    }
}
