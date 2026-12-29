using System.Text;
using System.Text.Json;
using Algosafe.Core.Keys;
using Algosafe.Core.Remote;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Stockages WebDAV utilisés sans l'application du fournisseur (0.27.0) : kDrive, Nextcloud, ownCloud, pCloud…
/// Le dossier WebDAV choisi joue le rôle du partage : il est recopié (fichiers chiffrés seulement) dans
/// <c>%LOCALAPPDATA%\Algosafe\distant\&lt;id&gt;\partage</c>, et l'agent travaille sur cette copie comme sur un partage
/// réseau. Le mot de passe d'application est protégé par le compte Windows (DPAPI), jamais écrit en clair.
/// </summary>
internal static class RemoteShares
{
    internal sealed record Entry(string Id, string Url, string User);

    private static readonly WindowsAccountKeyProtection Protection = new();
    private static readonly object Gate = new();
    private static readonly Dictionary<string, DateTime> LastSync = [];
    private static readonly Dictionary<string, object> Locks = [];
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(15);

    private static string Dir => Path.Combine(AgentConfig.AppData, "distant");
    private static string ListPath => Path.Combine(Dir, "distants.json");

    public static IReadOnlyList<Entry> All()
    {
        try { return File.Exists(ListPath) ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllBytes(ListPath)) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    public static string MirrorOf(Entry e) => Path.Combine(Dir, e.Id, "partage");

    /// <summary>Stockage distant dont la copie contient <paramref name="sharePath"/> (null pour un partage ordinaire).</summary>
    public static Entry? For(string sharePath)
    {
        var full = Path.GetFullPath(sharePath).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return All().FirstOrDefault(e => full.StartsWith(MirrorOf(e) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    private static string IdFor(Uri url, string user) =>
        Convert.ToHexString(Core.Crypto.Primitives.Sha256(Encoding.UTF8.GetBytes(url.AbsoluteUri.TrimEnd('/') + "\n" + user)))[..16].ToLowerInvariant();

    private static WebDavStore Open(Entry e)
    {
        var blob = File.ReadAllBytes(Path.Combine(Dir, e.Id, "mot-de-passe.bin"));
        var password = Encoding.UTF8.GetString(Protection.Unprotect(blob));
        return new WebDavStore(new Uri(e.Url), e.User, password);
    }

    private static RemoteMirror Mirror(Entry e, WebDavStore store) =>
        new(store, MirrorOf(e), Path.Combine(Dir, e.Id, "etat.json"), Environment.MachineName);

    /// <summary>
    /// Ajoute (ou met à jour) un stockage WebDAV : vérifie l'accès, enregistre le mot de passe protégé, fait la première
    /// copie. Renvoie le dossier local qui tient lieu de partage.
    /// </summary>
    public static string Add(Uri url, string user, string appPassword)
    {
        using (var test = new WebDavStore(url, user, appPassword))
        {
            // Identifiants refusés : UnauthorizedAccessException. Adresse mal saisie : dit tout de suite, pas à chaque envoi.
            if (!test.ExistsAsync().GetAwaiter().GetResult())
                throw new IOException(T("Aucun dossier à cette adresse WebDAV : vérifiez-la, ou créez d'abord le dossier chez le fournisseur.",
                    "No folder at this WebDAV address: check it, or create the folder at the provider first."));
            test.ListAsync("").GetAwaiter().GetResult();
        }
        var entry = new Entry(IdFor(url, user), url.AbsoluteUri, user);
        lock (Gate)
        {
            Directory.CreateDirectory(Path.Combine(Dir, entry.Id));
            File.WriteAllBytes(Path.Combine(Dir, entry.Id, "mot-de-passe.bin"), Protection.Protect(Encoding.UTF8.GetBytes(appPassword)));
            var list = All().Where(e => e.Id != entry.Id).Append(entry).ToList();
            File.WriteAllBytes(ListPath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(list));
            File.Move(ListPath + ".tmp", ListPath, overwrite: true); // une liste à moitié écrite ferait oublier tous les stockages
        }
        Sync(entry, force: true, log: Program.Log);
        return MirrorOf(entry);
    }

    /// <summary>
    /// Synchronise la copie du stockage qui contient <paramref name="sharePath"/> (rien pour un partage ordinaire).
    /// Au plus une fois toutes les 15 s, sauf <paramref name="force"/>. Renvoie true si quelque chose a changé ici.
    /// </summary>
    /// <exception cref="IOException">Stockage injoignable (l'agent continue sur la copie, envoyée plus tard).</exception>
    public static bool SyncFor(string sharePath, bool force, Action<string> log) =>
        For(sharePath) is { } e && Sync(e, force, log);

    private static bool Sync(Entry e, bool force, Action<string> log)
    {
        object gate;
        lock (Gate)
        {
            if (!Locks.TryGetValue(e.Id, out gate!)) Locks[e.Id] = gate = new object();
            if (!force && LastSync.TryGetValue(e.Id, out var last) && DateTime.UtcNow - last < MinInterval) return false;
        }
        lock (gate)
        {
            try
            {
                using var store = Open(e);
                var r = Mirror(e, store).SyncAsync().GetAwaiter().GetResult();
                lock (Gate) LastSync[e.Id] = DateTime.UtcNow;
                if (r.Changed)
                    log($"WebDAV {new Uri(e.Url).Host} : {r.Downloaded} reçu(s), {r.Uploaded} envoyé(s), {r.DeletedHere + r.DeletedThere} supprimé(s), {r.Conflicts} copie(s) en conflit.");
                foreach (var err in r.Errors) log("WebDAV : " + err);
                return r.Downloaded + r.DeletedHere + r.Conflicts > 0;
            }
            catch (HttpRequestException ex) { throw new IOException(T($"Stockage WebDAV injoignable : {ex.Message}", $"WebDAV storage unreachable: {ex.Message}"), ex); }
            // Mot de passe d'application révoqué : l'accès au stockage manque, pas l'accès au dossier chiffré.
            catch (UnauthorizedAccessException ex) { throw new IOException(ex.Message, ex); }
            catch (TaskCanceledException ex) { throw new IOException(T("Stockage WebDAV : délai dépassé.", "WebDAV storage: timed out."), ex); }
        }
    }
}

/// <summary>Choix d'un stockage WebDAV (adresse, identifiant, mot de passe d'application) ; première copie comprise.</summary>
internal sealed class WebDavDialog : SimpleDialog
{
    private readonly TextBox _url = new() { Width = 360, PlaceholderText = "https://…/remote.php/dav/files/nom/Algosafe/" };
    private readonly TextBox _user = new() { Width = 360 };
    private readonly TextBox _password = new() { Width = 360, UseSystemPasswordChar = true };

    public WebDavDialog() : base(T("Algosafe — stockage WebDAV", "Algosafe — WebDAV storage"), T("Se connecter", "Connect"))
    {
        AddRow(T("Adresse WebDAV :", "WebDAV address:"), _url);
        AddRow(T("Identifiant :", "User name:"), _user);
        AddRow(T("Mot de passe d'application :", "App password:"), _password);
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = T("Adresse du dossier qui contient (ou contiendra) les dossiers Algosafe, chez kDrive, Nextcloud, ownCloud, pCloud… " +
                     "Créez un mot de passe d'application chez le fournisseur : n'utilisez pas le mot de passe de votre compte. " +
                     "Le fournisseur ne voit que des fichiers chiffrés.",
                     "Address of the folder that holds (or will hold) the Algosafe folders, at kDrive, Nextcloud, ownCloud, pCloud… " +
                     "Create an app password at the provider: do not use your account password. The provider only sees encrypted files."),
        });
    }

    /// <summary>Dossier local qui tient lieu de partage.</summary>
    public string? MirrorPath { get; private set; }

    protected override bool Accept()
    {
        if (!Uri.TryCreate(_url.Text.Trim(), UriKind.Absolute, out var url)) throw new ArgumentException(T("Adresse WebDAV invalide.", "Invalid WebDAV address."));
        if (_user.Text.Trim().Length == 0 || _password.Text.Length == 0) throw new ArgumentException(T("Identifiant et mot de passe d'application obligatoires.", "User name and app password are required."));
        var (user, password) = (_user.Text.Trim(), _password.Text);
        try
        {
            WorkProgressForm.Run(this, T("Connexion au stockage en ligne", "Connecting to the online storage"),
                T("La première fois, le contenu chiffré est copié sur ce poste : cela peut prendre plusieurs minutes.", "The first time, the encrypted content is copied to this PC: this can take several minutes."),
                _ => MirrorPath = RemoteShares.Add(url, user, password));
        }
        catch (HttpRequestException ex) { throw new IOException(T($"Stockage WebDAV injoignable : {ex.Message}", $"WebDAV storage unreachable: {ex.Message}"), ex); }
        return true;
    }
}
