using System.Diagnostics;
using System.Text.Json;
using Algosafe.Core.Updates;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Mises à jour automatiques : toutes les heures, l'agent lit le dossier des mises à jour sur le partage
/// (par défaut « algosafe\mises-a-jour » à côté des dossiers), vérifie la signature (clé d'un installateur des réglages
/// du parc épinglés, qui a validé une version publiée sur GitHub, et signature de l'éditeur par sa clé de sécurité si ses
/// clés sont épinglées dans l'agent), refuse tout retour en arrière, copie et vérifie les fichiers, les installe à côté de lui et redémarre.
/// </summary>
internal sealed class UpdateService : IDisposable
{
    private readonly EditorKeys? _editor;
    private readonly AgentConfig _config;
    private readonly Action<string> _log;
    private readonly Action<UpdateManifest> _installed;
    private readonly System.Threading.Timer _timer;
    private int _running;

    private static string StatePath => Path.Combine(AgentConfig.AppData, "mise-a-jour.json");

    /// <summary>Copies locales des versions téléchargées (vérifiées avant installation), vidées une fois la version installée.</summary>
    internal static string LocalStaging => Path.Combine(AgentConfig.AppData, "mises-a-jour");
    private sealed record UpdateState(string InstalledVersion);

    public UpdateService(AgentConfig config, Action<string> log, Action<UpdateManifest> installed)
    {
        _log = msg => log("[Mises à jour] " + msg);
        _installed = installed;
        _config = config;
        _editor = Editor;
        _timer = new System.Threading.Timer(_ => CheckNow(), null, TimeSpan.FromMinutes(2), TimeSpan.FromHours(1));
    }

    public string UpdatesDir => DirFor(_config);

    /// <summary>
    /// Dossier des mises à jour de ce poste : le réglage, sinon à côté du premier dossier relié. S'il n'y en a pas là (ou
    /// aucun dossier relié), celui placé à côté des réglages du parc suivi (0.52.1). L'emplacement ne donne aucune confiance :
    /// seules les signatures comptent. Chaîne vide : aucun emplacement connu.
    /// </summary>
    public static string DirFor(AgentConfig c)
    {
        if (c.Updates is not null) return c.Updates;
        static string Beside(string path) => Path.Combine(ShareLayout.Parent(path), "algosafe", "mises-a-jour");
        var own = c.Folders.FirstOrDefault()?.SharePath is { } share ? Beside(share) : null;
        var fleet = (c.Fleet ?? c.LastFleet) is { } f ? Beside(f) : null;
        if (own is null) return fleet ?? "";
        return fleet is not null && !Directory.Exists(own) && Directory.Exists(fleet) ? fleet : own;
    }

    /// <summary>
    /// Clés admises pour signer une version : les installateurs des réglages du parc épinglés sur ce poste, qui valident
    /// les versions publiées sur GitHub. La signature de l'éditeur s'y ajoute (<see cref="Editor"/>).
    /// </summary>
    public Func<byte[], bool> Trusted()
    {
        var keys = new List<byte[]>();
        try
        {
            if (FleetService.Load(_config)?.Current is { } fleet) keys.AddRange(fleet.Installers.Select(i => i.SigningKey));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return k => keys.Any(t => t.AsSpan().SequenceEqual(k));
    }

    /// <summary>Version installée : la plus grande entre celle de l'exécutable et la dernière mise à jour appliquée (anti-retour arrière).</summary>
    public static Version Installed
    {
        get
        {
            var own = typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0);
            try
            {
                if (File.Exists(StatePath) && JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(StatePath)) is { } s
                    && Version.TryParse(s.InstalledVersion, out var v) && v > own) return v;
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
            return own;
        }
    }

    /// <summary>
    /// Clés de sécurité de l'éditeur (YubiKey) épinglées à la compilation (editeur-webauthn.json) ; null tant qu'aucune
    /// n'y figure. Une version qui change ces clés doit elle-même être signée par une clé encore épinglée.
    /// </summary>
    internal static EditorKeys? Editor => _editorKeys.Value;

    private static readonly Lazy<EditorKeys?> _editorKeys = new(() =>
    {
        using var s = typeof(UpdateService).Assembly.GetManifestResourceStream(EditorKeys.FileName);
        if (s is null) return null;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return EditorKeys.Parse(m.ToArray());
    });

    /// <summary>
    /// Regarde le dossier des mises à jour du partage et installe une version plus récente signée. Renvoie une phrase
    /// lisible sur le résultat (à jour, désactivé, refusé, erreur), montrée quand la recherche est lancée à la main.
    /// </summary>
    public string CheckNow()
    {
        var updatesDir = UpdatesDir;
        if (updatesDir == "") return T("Partage : aucun dossier des mises à jour (aucun dossier Algosafe sur un partage).", "Share: no updates folder (no Algosafe folder on a share).");
        if (Interlocked.Exchange(ref _running, 1) == 1) return T("Partage : une vérification est déjà en cours.", "Share: a check is already running.");
        try
        {
            if (Algosafe.Core.Fleet.FleetCache.Read().AutoUpdate == false) // désactivé par l'installateur pour ce poste
                return T("Partage : les mises à jour automatiques de ce poste sont désactivées par l'installateur du parc.", "Share: automatic updates for this PC are turned off by the fleet installer.");
            if (!Directory.Exists(updatesDir)) return MissingUpdatesDir(updatesDir);
            var installDir = Path.GetDirectoryName(Environment.ProcessPath)!;
            string? refused = null;
            var manifest = Updater.Check(updatesDir, Trusted(), Installed, m => { refused = m; _log(m); }, _editor);
            if (manifest is null)
                return refused is not null
                    ? T("Partage : ", "Share: ") + refused
                    : T($"Partage : aucune version plus récente dans {updatesDir}.", $"Share: no newer version in {updatesDir}.");
            if (!IsUserWritable(installDir))
            {
                _log($"Version {manifest.Version} disponible, mais l'agent est installé hors du profil ({installDir}) : mise à jour manuelle.");
                return T($"Partage : version {manifest.Version} disponible, mais l'agent est installé hors du profil ({installDir}) : mise à jour manuelle.", $"Share: version {manifest.Version} available, but the agent is installed outside the profile ({installDir}): manual update.");
            }
            _log($"Version {manifest.Version} disponible : vérification des fichiers.");
            var staged = Updater.Stage(updatesDir, manifest, LocalStaging);
            InstallStaged(staged, manifest);
            return T($"Partage : version {manifest.Version} installée, l'agent redémarre.", $"Share: version {manifest.Version} installed, the agent restarts.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or FormatException or InvalidOperationException)
        {
            _log("Vérification impossible : " + ex.Message);
            return T("Partage : vérification impossible : ", "Share: check failed: ") + ex.Message;
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    /// <summary>
    /// Dossier des mises à jour absent : il n'est créé qu'au premier dépôt d'une version validée par l'installateur du parc.
    /// Sans réglages du parc, ce poste prend ses versions sur la page GitHub et n'en a pas besoin.
    /// </summary>
    private string MissingUpdatesDir(string updatesDir)
    {
        var share = Path.GetDirectoryName(Path.GetDirectoryName(updatesDir.TrimEnd('\\', '/')));
        if (share is not null && !Directory.Exists(share))
            return T($"Partage : injoignable ({share}).", $"Share: unreachable ({share}).");
        bool fleet;
        try { fleet = FleetService.Load(_config) is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { fleet = false; }
        return fleet
            ? T($"Partage : pas encore de dossier des mises à jour. Il sera créé quand l'installateur du parc validera une version ({updatesDir}).",
                $"Share: no updates folder yet. It will be created when the fleet installer approves a version ({updatesDir}).")
            : T("Partage : non utilisé, ce poste n'a pas de réglages du parc. Il prend ses versions sur la page GitHub (ci-dessous).",
                "Share: not used, this PC has no fleet settings. It gets its versions from the GitHub page (below).");
    }

    /// <summary>Installe des fichiers vérifiés à côté de l'agent, note la version (anti-retour arrière) et redémarre.</summary>
    public void InstallStaged(string staged, UpdateManifest manifest)
    {
        var installDir = Path.GetDirectoryName(Environment.ProcessPath)!;
        if (!IsUserWritable(installDir)) throw new InvalidOperationException(T($"L'agent est installé hors du profil ({installDir}) : mise à jour manuelle.", $"The agent is installed outside the profile ({installDir}): manual update."));
        Updater.Install(staged, manifest, installDir);
        Directory.CreateDirectory(AgentConfig.AppData);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(new UpdateState(manifest.Version)));
        _log($"Version {manifest.Version} installée dans {installDir}.");
        ClearLocalStaging();
        _installed(manifest);
    }

    /// <summary>Lance le nouvel agent, qui attendra la fin de celui-ci avant de démarrer.</summary>
    public static void Restart()
    {
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--attendre {Environment.ProcessId}") { UseShellExecute = false });
    }

    /// <summary>
    /// Efface les copies locales des versions téléchargées déjà installées : les fichiers sont à côté de l'agent, ces copies
    /// (une par version, chacune de la taille des exécutables) ne servent plus. Un dossier encore tenu par l'antivirus est
    /// effacé au prochain démarrage (<see cref="CleanUpAfterStart"/>).
    /// </summary>
    private void ClearLocalStaging() =>
        Updater.ClearStaging(LocalStaging, Installed, failed: m => _log("Copie locale non effacée, réessayée au prochain démarrage : " + m));

    /// <summary>
    /// Ménage au démarrage (0.40.0), une minute après, quand l'agent remplacé est arrêté et que l'antivirus a fini : copies
    /// locales des versions installées (avant, une copie tenue par l'antivirus au moment de l'installation restait jusqu'à la
    /// mise à jour suivante, qui en laissait souvent une autre) et anciens exécutables « .ancien » à côté de l'agent.
    /// </summary>
    public static void CleanUpAfterStart(Action<string> log)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            try
            {
                void Failed(string m) => log("[Mises à jour] Non effacé : " + m);
                var staged = Updater.ClearStaging(LocalStaging, Installed, patient: true, failed: Failed);
                var installDir = Path.GetDirectoryName(Environment.ProcessPath);
                var replaced = installDir is not null && IsUserWritable(installDir)
                    ? Updater.ClearReplaced(installDir, patient: true, failed: Failed) : [];
                if (staged.Count + replaced.Count > 0)
                    log($"[Mises à jour] Anciennes versions effacées du poste : {string.Join(", ", staged.Concat(replaced))}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log("[Mises à jour] Ménage impossible : " + ex.Message); }
        });
    }

    private static bool IsUserWritable(string dir)
    {
        var full = Path.GetFullPath(dir);
        return full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => _timer.Dispose();
}
