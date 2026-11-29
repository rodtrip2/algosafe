using System.Diagnostics;
using System.Runtime.InteropServices;
using Algosafe.Core.Keys;
using Microsoft.Win32;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows10.0.16299")]

namespace Algosafe.Agent;

/// <summary>
/// Agent Algosafe : icône dans la zone de notification, un dossier local par dossier chiffré du partage.
///
///   algosafe-agent                                  copie téléchargée : assistant d'installation ; copie installée : démarre l'agent
///   algosafe-agent demarrer                         démarre l'agent sans l'installer (essais)
///   algosafe-agent installer [--services "\\serveur\partage\.algosafe-services" --empreinte <hex>] [--parc "\\serveur\partage\.algosafe-parc" --parc-empreinte <hex>]
///                            [--dossier-local <chemin>] [--sans-domaine oui|non] [--forcer]
///                                                   installe dans %LOCALAPPDATA%\Algosafe\programme et lance à l'ouverture de session
///   algosafe-agent desinstaller                     retire le programme et le lancement automatique (garde identité, clés et partage)
///   algosafe-agent ajouter "\\serveur\partage\Cardio" [nom local] [--hors-ligne]
///   algosafe-agent retirer "nom local"
///   algosafe-agent hors-ligne "nom local" oui|non [--jours 7|14|30|illimite]
///   algosafe-agent parano "nom local" oui|non
///   algosafe-agent liste
///   algosafe-agent sauvegarde E:\ | non               disque de sauvegarde quotidienne
///   algosafe-agent rapport [dossier]                rapport de diagnostic masqué (zip, Bureau par défaut)
///   algosafe-agent diagnostic                       ouvre chaque dossier, synchronise une fois et affiche le détail
/// </summary>
internal static class Program
{
    private static readonly string LogPath = Path.Combine(AgentConfig.AppData, "agent.log");
    internal static string LogFile => LogPath;
    private static readonly object LogGate = new();

    [STAThread]
    private static int Main(string[] args)
    {
        // Redémarrage après une mise à jour : attendre la fin de l'ancien agent (il tient le verrou de session).
        if (args.Length == 2 && args[0] == "--attendre" && int.TryParse(args[1], out var pid))
        {
            try { using var old = Process.GetProcessById(pid); old.WaitForExit(30_000); } catch (ArgumentException) { }
            args = [];
        }
        bool setup = args.Length == 0 && !Installer.IsInstalledCopy;
        if (args is ["demarrer"]) args = [];
        if (args.Length > 0) return RunCommand(args);
        if (setup) return RunSetup();

        // Toute erreur au démarrage doit laisser une trace. Main ne touche pas à Windows Forms : si son
        // chargement échoue, l'erreur survient dans RunTray, après l'écriture du journal.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Fatal(e.ExceptionObject as Exception);
        try
        {
            Log($"Démarrage de l'agent {Version} (Windows {Environment.OSVersion.Version}, {Environment.ProcessPath}).");
            return RunTray();
        }
        catch (Exception ex)
        {
            Fatal(ex);
            return 1;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int RunTray()
    {
        using var mutex = new Mutex(true, @"Local\Algosafe-agent", out bool first);
        if (!first) { Log("Un agent est déjà lancé dans cette session : arrêt."); return 0; }
        Log("Initialisation de l'interface.");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Fatal(e.Exception);
        ApplicationConfiguration.Initialize();
        var config = AgentConfig.Load();
        if (NeedsOffDomainIdentity())
        {
            Log("Poste hors domaine sans identité Algosafe : création ou restauration.");
            using var dlg = new IdentityDialog(config);
            if (dlg.ShowDialog() != DialogResult.OK) { Log("Identité non créée : arrêt de l'agent."); return 0; }
            dlg.Finish();
        }
        Log("Interface initialisée, ouverture des dossiers.");
        using var tray = new TrayApp(config, Log);
        Log("Icône affichée, agent en attente.");
        Application.Run();
        Log("Agent arrêté.");
        return 0;
    }

    /// <summary>
    /// Poste hors domaine sans identité sans domaine : il faut la créer ou la retrouver avant d'ouvrir des dossiers.
    /// </summary>
    internal static bool NeedsOffDomainIdentity() =>
        PcIdentity.OffDomainAllowed && !PcIdentity.HasOffDomainIdentity && !PcIdentity.IsDomainJoined();

    /// <summary>
    /// Double-clic sur le programme téléchargé : installe (dossier local au choix), ou démarre la copie déjà installée
    /// si elle est aussi récente. Aucune commande à taper.
    /// </summary>
    private static int RunSetup()
    {
        var installed = Installer.InstalledVersion();
        if (installed is not null && installed >= new Version(Version))
        {
            Process.Start(new ProcessStartInfo(Installer.InstalledAgent) { UseShellExecute = true });
            return 0;
        }
        try
        {
            Log($"Assistant d'installation de l'agent {Version} (installée : {installed?.ToString() ?? "aucune"}).");
            ApplicationConfiguration.Initialize();
            var config = AgentConfig.Load();
            using var dlg = new SetupDialog(config, install: true, installed);
            if (dlg.ShowDialog() != DialogResult.OK) return 1;
            MessageBox.Show("Algosafe est installé et démarré : son icône est près de l'horloge (cliquez sur ^ si elle est masquée).\n\n" +
                            "Ajoutez ou créez vos dossiers par le menu de cette icône. Vous pouvez supprimer le fichier téléchargé.",
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception ex)
        {
            Fatal(ex);
            return 1;
        }
    }

    internal static string Version => typeof(Program).Assembly.GetName().Version?.ToString() ?? "?";

    private static void Fatal(Exception? ex)
    {
        try { Log("ERREUR FATALE : " + ex); } catch { }
        try { ShowError(ex); } catch { }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ShowError(Exception? ex)
        => MessageBox.Show($"L'agent Algosafe s'est arrêté sur une erreur :\n\n{ex?.Message}\n\nDétail dans {LogPath}",
            "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Error);

    /// <summary>
    /// Ouvre chaque dossier relié comme le ferait l'agent, synchronise une fois et affiche le résultat dans la console.
    /// À lancer agent arrêté (une seule connexion par racine Cloud Files).
    /// </summary>
    private static int Diagnose(AgentConfig config)
    {
        Console.WriteLine($"Agent {Version}, Windows {Environment.OSVersion.Version}, dossier local racine : {config.Root}");
        if (config.Folders.Count == 0) { Console.WriteLine("Aucun dossier relié."); return 1; }
        int failures = 0;
        foreach (var link in config.Folders)
        {
            Console.WriteLine($"--- {link.LocalName} ({link.SharePath})");
            try
            {
                using var agent = new FolderAgent(link, config, null, m => { Console.WriteLine("  " + m); Log(m); });
                Console.WriteLine("  Racine Cloud Files enregistrée et connectée : " + agent.LocalPath);
                agent.SyncNow();
                Console.WriteLine("  Statut : " + agent.LastStatus);
                foreach (var f in new DirectoryInfo(agent.LocalPath).EnumerateFileSystemInfos())
                    Console.WriteLine($"  local : {f.Name}  [{f.Attributes}]");
                if (agent.LastStatus != "à jour") failures++;
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine("  ÉCHEC : " + ex);
                Log($"[{link.LocalName}] Diagnostic : {ex}");
            }
        }
        return failures == 0 ? 0 : 1;
    }

    private static int RunCommand(string[] args)
    {
        AttachConsole(-1);
        Console.WriteLine();
        var config = AgentConfig.Load();
        try
        {
            switch (args[0])
            {
                case "ajouter" when args.Length >= 2:
                {
                    var share = Path.GetFullPath(args[1]);
                    if (!FolderJournal.Exists(share)) throw new InvalidOperationException("Ce dossier n'est pas un dossier Algosafe : créez-le d'abord avec algosafe dossier creer.");
                    var name = args.Length >= 3 && !args[2].StartsWith("--") ? args[2] : Path.GetFileName(share.TrimEnd('\\', '/'));
                    if (config.Folders.Any(f => string.Equals(f.LocalName, name, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException($"Un dossier local « {name} » existe déjà.");
                    // Vérifie tout de suite que le compte peut ouvrir le dossier.
                    Guid folderId;
                    var shareIdentities = new IdentityStore(config.Directory ?? Path.Combine(Path.GetDirectoryName(share)!, ".algosafe-annuaire"));
                    using (var test = Algosafe.Core.Sync.SecureFolder.Open(share, PcIdentity.For(shareIdentities), shareIdentities, PinStore.Default()))
                    {
                        Console.WriteLine($"Accès vérifié ({(test.CanWrite ? "lecture et écriture" : "lecture seule")}).");
                        folderId = test.Journal.Current.FolderId;
                    }
                    config.Folders.Add(new FolderLink(share, name) { FolderId = folderId, Offline = args.Contains("--hors-ligne") });
                    config.Save();
                    EnableAutostart();
                    Console.WriteLine($"Dossier ajouté : {Path.Combine(config.Root, name)}");
                    Console.WriteLine("Relancez l'agent (icône près de l'horloge, Quitter, puis algosafe-agent) pour l'activer.");
                    return 0;
                }
                case "retirer" when args.Length >= 2:
                {
                    var link = config.Folders.FirstOrDefault(f => string.Equals(f.LocalName, args[1], StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"Aucun dossier local « {args[1]} ».");
                    config.Folders.Remove(link);
                    config.Save();
                    try { CloudFiles.SyncRoot.Unregister(Path.Combine(config.Root, link.LocalName)); } catch (IOException) { }
                    link.DeleteMirror();
                    Console.WriteLine("Dossier retiré. Les fichiers chiffrés du partage ne sont pas touchés ; vous pouvez supprimer le dossier local.");
                    return 0;
                }
                case "hors-ligne" when args.Length >= 3:
                {
                    var link = config.Folders.FirstOrDefault(f => string.Equals(f.LocalName, args[1], StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"Aucun dossier local « {args[1]} ».");
                    link.Offline = args[2] is "oui" or "on" or "1";
                    var j = Array.IndexOf(args, "--jours");
                    if (j > 0 && j + 1 < args.Length)
                        link.OfflineDays = args[j + 1] switch { "7" => null, "14" => 14, "30" => 30, "illimite" or "sans-limite" => 0,
                            _ => throw new ArgumentException("Durée : 7, 14, 30 ou illimite.") };
                    config.Save();
                    Console.WriteLine($"« {link.LocalName} » : disponible hors ligne {(link.Offline ? "oui" : "non")}, durée {link.OfflineLabel}. Relancez l'agent pour l'appliquer (ou utilisez le menu de l'icône).");
                    return 0;
                }
                case "parano" when args.Length >= 3:
                {
                    var link = config.Folders.FirstOrDefault(f => string.Equals(f.LocalName, args[1], StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"Aucun dossier local « {args[1]} ».");
                    link.Paranoid = args[2] is "oui" or "on" or "1";
                    config.Save();
                    Console.WriteLine($"« {link.LocalName} » : mode parano {(link.Paranoid ? "oui (aucune copie en clair gardée sur ce poste ; hors ligne = copie chiffrée)" : "non")}. Relancez l'agent pour l'appliquer (ou utilisez le menu de l'icône).");
                    return 0;
                }
                case "diagnostic":
                    return Diagnose(config);
                case "rapport":
                {
                    var zip = DiagnosticReport.Create(config, LogPath, args.Length >= 2 ? args[1] : null);
                    Console.WriteLine($"Rapport créé (noms, chemins, SID et codes masqués) : {zip}");
                    return 0;
                }
                case "installer":
                {
                    if (OptionValue(args, "--dossier-local") is { } root)
                    {
                        if (config.Folders.Count > 0) throw new InvalidOperationException("Des dossiers sont déjà reliés : le dossier local ne peut pas changer.");
                        config.LocalRoot = SetupDialog.CheckRoot(root);
                        config.Save();
                    }
                    if (OptionValue(args, "--parc-empreinte") is { } fleetFingerprint)
                        FleetService.Pin(config, OptionValue(args, "--parc"), fleetFingerprint, Console.WriteLine);
                    else if (OptionValue(args, "--parc") is not null) throw new ArgumentException("--parc demande aussi --parc-empreinte (donnée par l'installateur).");
                    if (OptionValue(args, "--sans-domaine") is { } off)
                    {
                        if (PcIdentity.OffDomainImposedBy is { } by) Console.WriteLine($"Mode sans domaine réglé par {by} : option ignorée.");
                        else PcIdentity.SetOffDomainAllowed(off is not ("non" or "no" or "0"));
                    }
                    return Installer.Install(args.Contains("--forcer"), Console.WriteLine, OptionValue(args, "--services"), OptionValue(args, "--empreinte"));
                }
                case "desinstaller":
                    return args.Contains("--fenetre") ? Installer.UninstallWithWindow(config) : Installer.Uninstall(config, Console.WriteLine);
                case "sauvegarde" when args.Length >= 2:
                {
                    config.Backup = args[1] is "non" or "aucun" ? null : Path.GetFullPath(args[1]);
                    config.Save();
                    Console.WriteLine(config.Backup is null ? "Sauvegarde automatique désactivée."
                        : $"Sauvegarde quotidienne sur {config.Backup} dès que le disque est branché. Relancez l'agent pour l'appliquer.");
                    return 0;
                }
                case "liste":
                    foreach (var f in config.Folders) Console.WriteLine($"{f.LocalName,-25} {f.SharePath}{(f.Offline ? "  (hors ligne)" : "")}{(f.Paranoid ? "  (parano)" : "")}");
                    if (config.Folders.Count == 0) Console.WriteLine("Aucun dossier. Utilisez : algosafe-agent ajouter <dossier du partage>");
                    return 0;
                default:
                    Console.WriteLine("Usage : algosafe-agent [installer [--services <liste> --empreinte <hex>] [--parc <dossier> --parc-empreinte <hex>] [--forcer] | desinstaller | ajouter <dossier du partage> [nom local] [--hors-ligne] | retirer <nom local> | hors-ligne <nom local> oui|non | parano <nom local> oui|non | sauvegarde <disque>|non | liste | diagnostic | rapport [dossier]]");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Erreur : " + ex.Message);
            Log($"Commande {args[0]} : {ex}");
            return 1;
        }
    }

    private static string? OptionValue(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>Lancement à l'ouverture de session (clé HKCU\...\Run : aucun droit administrateur).</summary>
    internal static void EnableAutostart() => Installer.SetAutostart();

    internal static void Log(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
        lock (LogGate)
        {
            Directory.CreateDirectory(AgentConfig.AppData);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 5_000_000)
                File.Move(LogPath, LogPath + ".1", overwrite: true);
            File.AppendAllText(LogPath, line + Environment.NewLine);
        }
    }

    internal static void OpenLog() { if (File.Exists(LogPath)) Process.Start(new ProcessStartInfo(LogPath) { UseShellExecute = true }); }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}

/// <summary>Icône de la zone de notification et ses menus.</summary>
internal sealed class TrayApp : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly List<FolderAgent> _agents = [];
    private readonly Action<string> _log;
    private readonly SynchronizationContext _ui;
    private readonly AgentConfig _config;
    private readonly UpdateService _updates;
    private readonly ReleaseWatcher _releases;
    private readonly BackupService _backup;
    private readonly System.Threading.Timer _fleetTimer;
    private Algosafe.Core.Fleet.FleetSettings _fleet = Algosafe.Core.Fleet.FleetSettings.None;
    private enum FleetRole { None, Installer, CanCreate }
    private FleetRole _fleetRole;

    public TrayApp(AgentConfig config, Action<string> log)
    {
        _log = log;
        _config = config;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _icon = new NotifyIcon { Icon = SystemIcons.Shield, Text = "Algosafe", Visible = true };
        var failed = new List<string>();
        foreach (var link in config.Folders)
        {
            try { StartAgent(link); }
            catch (Exception ex)
            {
                log($"[{link.LocalName}] Ouverture impossible : {ex}");
                failed.Add($"{link.LocalName} : {ex.Message}");
            }
        }
        log($"Agent démarré, {_agents.Count} dossier(s) ouvert(s) sur {config.Folders.Count}.");
        SaveConfig(); // identifiants des dossiers, pour démarrer plus tard sans le partage
        _updates = new UpdateService(config, log, m => _ui.Post(_ => Updated(m), null));
        _releases = new ReleaseWatcher(config, log, (r, m, role) => _ui.Post(_ => AnnounceRelease(r, m, role), null));
        _backup = new BackupService(config, () => { lock (_agents) return _agents.ToList(); }, log,
            (title, text, icon) => _ui.Post(_ => _icon.ShowBalloonTip(10000, title, text, icon), null));
        ApplyFleet(refreshMenu: false);
        _fleetTimer = new System.Threading.Timer(_ => ApplyFleet(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Refresh();
        // Une bulle peut passer inaperçue (mode Ne pas déranger) : un dossier qui ne s'ouvre pas mérite une fenêtre.
        if (failed.Count > 0)
            MessageBox.Show("Ces dossiers n'ont pas pu être ouverts :\n\n" + string.Join("\n", failed) + "\n\nDétail dans le journal (menu de l'icône).",
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private FolderAgent StartAgent(FolderLink link)
    {
        var agent = new FolderAgent(link, _config, null, _log);
        agent.StatusChanged += () => _ui.Post(_ => Refresh(), null);
        agent.Notify += (title, text) => _ui.Post(_ => _icon.ShowBalloonTip(10000, title, text, ToolTipIcon.Warning), null);
        agent.NoticeRaised += (a, fresh) => _ui.Post(_ => ShowNotices(a, fresh, isNew: true), null);
        lock (_agents) _agents.Add(agent);
        return agent;
    }

    /// <summary>Relie un dossier sans redémarrer l'agent.</summary>
    private void AddLink(FolderLink link)
    {
        _config.Folders.Add(link);
        SaveConfig();
        Program.EnableAutostart();
        try
        {
            var agent = StartAgent(link);
            _log($"[{link.LocalName}] Dossier relié.");
            Refresh();
            System.Diagnostics.Process.Start(new ProcessStartInfo(agent.LocalPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log($"[{link.LocalName}] Ouverture impossible : {ex}");
            MessageBox.Show($"Le dossier a été ajouté mais ne s'ouvre pas :\n\n{ex.Message}", "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void AddExisting()
    {
        using var dlg = new AddFolderDialog(_config);
        if (dlg.ShowDialog() == DialogResult.OK && dlg.Link is { } link) AddLink(link);
    }

    private void CreateNew()
    {
        using var dlg = new CreateFolderDialog(_config);
        if (dlg.ShowDialog() != DialogResult.OK || dlg.Link is not { } link) return;
        if (dlg.PersonalCode is { } code) { using var c = new PersonalCodeDialog(code); c.ShowDialog(); }
        AddLink(link);
    }

    /// <summary>Retire le dossier de ce poste (les fichiers chiffrés du partage ne sont pas touchés).</summary>
    private void RemoveLink(FolderAgent a)
    {
        if (MessageBox.Show($"Retirer « {a.Name} » de cet ordinateur ?\n\nLes fichiers chiffrés du partage ne sont pas touchés ; le dossier local {a.LocalPath} " +
                            "ne sera plus synchronisé (vous pourrez le supprimer).", "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        lock (_agents) _agents.Remove(a);
        try { a.Dispose(); } catch (Exception ex) { _log("Arrêt : " + ex.Message); }
        try { CloudFiles.SyncRoot.Unregister(a.LocalPath); } catch (IOException ex) { _log("Désinscription : " + ex.Message); }
        a.Link.DeleteMirror();
        _config.Folders.RemoveAll(f => string.Equals(f.LocalName, a.Name, StringComparison.OrdinalIgnoreCase));
        SaveConfig();
        _log($"[{a.Name}] Dossier retiré de ce poste.");
        Refresh();
    }

    private void SaveConfig()
    {
        try { _config.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Réglages non enregistrés : " + ex.Message); }
    }

    private void Refresh()
    {
        var menu = new ContextMenuStrip();
        foreach (var a in _agents)
        {
            var folder = new ToolStripMenuItem($"{a.Name} — {a.LastStatus}");
            folder.DropDownItems.Add("Ouvrir dans l'Explorateur", null, (_, _) => Process.Start(new ProcessStartInfo(a.LocalPath) { UseShellExecute = true }));
            var offline = new ToolStripMenuItem($"Disponible hors ligne ({a.Link.OfflineLabel})" + (_fleet.OfflineAllowed == false ? Imposed : ""))
                { Checked = a.KeepOffline, CheckOnClick = true, Enabled = _fleet.OfflineAllowed != false };
            offline.Click += (_, _) =>
            {
                a.KeepOffline = offline.Checked;
                SaveConfig();
                _log($"[{a.Name}] Disponible hors ligne : {(offline.Checked ? "oui" : "non")}");
                Task.Run(a.SyncNow);
            };
            var duration = new ToolStripMenuItem("Durée sans contact avec le partage");
            foreach (var (label, days) in new (string, int?)[] { ("7 jours (par défaut)", null), ("14 jours", 14), ("30 jours", 30), ("Sans limite…", 0) })
            {
                var item = new ToolStripMenuItem(label) { Checked = a.Link.OfflineDays == days || (days is null && a.Link.OfflineDays == 7) };
                if (_fleet.MaxOfflineDays is { } max && (days == 0 || (days ?? 7) > max)) { item.Enabled = false; item.Text += Imposed; }
                item.Click += (_, _) => SetOfflineDays(a, days);
                duration.DropDownItems.Add(item);
            }
            folder.DropDownItems.Add(duration);
            folder.DropDownItems.Add(offline);
            var paranoid = new ToolStripMenuItem("Mode parano (aucune copie en clair sur ce poste)" + (_fleet.Paranoid is null ? "" : Imposed))
                { Checked = a.Paranoid, CheckOnClick = true, Enabled = _fleet.Paranoid is null };
            paranoid.Click += (_, _) => SetParanoid(a, paranoid.Checked);
            folder.DropDownItems.Add(paranoid);
            folder.DropDownItems.Add(a.IsAdmin ? "Partager…" : "Membres du dossier…", null, (_, _) => ShowShare(a));
            if (a.Conflicts.Count > 0)
                folder.DropDownItems.Add($"Conflits à résoudre ({a.Conflicts.Count})…", null, (_, _) => { using var f = new ConflictForm(a); f.ShowDialog(); });
            var elsewhere = a.OpenElsewhere();
            if (elsewhere.Count > 0)
                folder.DropDownItems.Add($"Ouverts sur d'autres postes ({elsewhere.Count})…", null, (_, _) => MessageBox.Show(
                    string.Join("\n", elsewhere.Select(x => $"{x.Name} : {x.Who}, depuis {x.Since.ToLocalTime():HH:mm}")),
                    $"Algosafe — {a.Name}", MessageBoxButtons.OK, MessageBoxIcon.Information));
            folder.DropDownItems.Add("Corbeille du dossier…", null, (_, _) => { using var f = new TrashForm(a); f.ShowDialog(); });
            folder.DropDownItems.Add("Versions précédentes d'un fichier…", null, (_, _) => ShowVersions(a));
            if (a.HeldDeletions > 0)
                folder.DropDownItems.Add($"Suppressions suspectes ({a.HeldDeletions})…", null, (_, _) => ConfirmHeld(a));
            if (a.PlainFiles.Count > 0)
                folder.DropDownItems.Add($"Fichiers en clair sur le partage ({a.PlainFiles.Count})…", null, (_, _) => ShowPlainFiles(a));
            folder.DropDownItems.Add("Retirer de cet ordinateur…", null, (_, _) => RemoveLink(a));
            if (a.IsAdmin)
                folder.DropDownItems.Add($"Avis de récupération ({a.Notices.Count})…", null, (_, _) => ShowNotices(a, a.Notices, isNew: false));
            if (a.IsAdmin)
                folder.DropDownItems.Add("Activité du dossier…", null, (_, _) => { using var f = new ActivityForm(a); f.ShowDialog(); });
            folder.DropDownItems.Add("Vérifier l'intégrité du dossier", null, (_, _) => VerifyFolder(a));
            folder.DoubleClick += (_, _) => Process.Start(new ProcessStartInfo(a.LocalPath) { UseShellExecute = true });
            menu.Items.Add(folder);
        }
        if (_agents.Count == 0) menu.Items.Add(new ToolStripMenuItem("Aucun dossier") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Ajouter un dossier existant…", null, (_, _) => AddExisting());
        menu.Items.Add("Créer un dossier sécurisé…", null, (_, _) => CreateNew());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Mon empreinte…", null, (_, _) => ShowMyFingerprint());
        if (PcIdentity.HasOffDomainIdentity)
            menu.Items.Add("Protection de mon identité…", null, (_, _) =>
            {
                using var dlg = new ProtectionDialog();
                if (dlg.ShowDialog() == DialogResult.OK && dlg.Applied is not null)
                    MessageBox.Show("Protection changée. Elle servira au prochain démarrage de l'agent.", "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        if (_fleetRole == FleetRole.Installer) menu.Items.Add("Gérer le parc…", null, (_, _) => ManageFleet());
        else if (_fleetRole == FleetRole.CanCreate) menu.Items.Add("Devenir installateur du parc…", null, (_, _) => CreateFleet());
        menu.Items.Add("Réglages…", null, (_, _) =>
        {
            bool before = PcIdentity.OffDomainAllowed;
            var root = _config.Root;
            using var dlg = new SetupDialog(_config, install: false);
            if (dlg.ShowDialog() != DialogResult.OK) return;
            Task.Run(() => ApplyFleet()); // empreinte du parc saisie
            if (before != PcIdentity.OffDomainAllowed || root != _config.Root)
                MessageBox.Show("Réglages enregistrés. Ils s'appliquent au prochain démarrage de l'agent (Quitter, puis relancer Algosafe).",
                    "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        });
        menu.Items.Add("Synchroniser maintenant", null, (_, _) => Task.Run(() => _agents.ForEach(a => a.SyncNow())));
        var last = BackupService.LastSuccess;
        menu.Items.Add(_config.Backup is null ? "Sauvegarder maintenant (aucun disque réglé)"
            : $"Sauvegarder maintenant sur {_config.Backup}" + (last is null ? "" : $" (dernière : {last.Value.ToLocalTime():dd/MM HH:mm})"),
            null, (_, _) => Task.Run(() => _backup.RunNow()));
        if (_backup.Blocked)
            menu.Items.Add("Sauvegarder quand même (garde-fou rançongiciel)", null, (_, _) =>
            {
                if (MessageBox.Show("Plus de 20 % des fichiers ont changé depuis la dernière sauvegarde. Si les fichiers s'ouvrent normalement, continuer ?",
                        "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    Task.Run(() => _backup.RunNow(force: true));
            });
        menu.Items.Add("Rechercher une mise à jour", null, (_, _) => Task.Run(async () => { _updates.CheckNow(); await _releases.CheckAsync(manual: true); }));
        menu.Items.Add("Ouvrir le journal", null, (_, _) => Program.OpenLog());
        menu.Items.Add("Créer un rapport de diagnostic", null, (_, _) => CreateReport());
        menu.Items.Add("Désinstaller Algosafe…", null, (_, _) =>
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "desinstaller --fenetre") { UseShellExecute = false }));
        menu.Items.Add("Quitter", null, (_, _) => { Dispose(); Application.Exit(); });
        var old = _icon.ContextMenuStrip;
        _icon.ContextMenuStrip = menu;
        old?.Dispose();
        // Icône d'alerte dès qu'un dossier a un problème (partage injoignable, fichier refusé…).
        _icon.Icon = _agents.Any(a => a.HasProblem) ? SystemIcons.Warning : SystemIcons.Shield;
        var status = _agents.Count == 0 ? "aucun dossier" : string.Join(", ", _agents.Select(a => $"{a.Name} : {a.LastStatus}"));
        _icon.Text = ("Algosafe — " + status)[..Math.Min(127, ("Algosafe — " + status).Length)];
    }

    /// <summary>Mise à jour installée : l'agent prévient, puis redémarre sur la nouvelle version.</summary>
    /// <summary>
    /// Nouvelle version sur la page GitHub : l'installateur la valide (déployée à tous les agents du partage, signée de sa
    /// clé), la remet à plus tard ou l'ignore. Sans réglages du parc, la validation installe sur ce poste seulement.
    /// </summary>
    private void AnnounceRelease(Algosafe.Core.Updates.PublishedRelease release, Algosafe.Core.Updates.UpdateManifest manifest, ReleaseWatcher.Role role)
    {
        var notes = release.Notes.Length > 1200 ? release.Notes[..1200] + "…" : release.Notes;
        var target = role == ReleaseWatcher.Role.Installer
            ? "Oui : la valider et la déployer à tous les agents du parc (signée de votre clé d'installateur)."
            : "Oui : l'installer sur ce PC.";
        var answer = MessageBox.Show(
            $"Algosafe {manifest.Version} est disponible (vous avez {UpdateService.Installed}).\n\n{notes}\n\n{target}\nNon : plus tard.\nAnnuler : ignorer cette version.",
            "Algosafe — nouvelle version", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Cancel) { ReleaseWatcher.Ignore(manifest.Version); return; }
        if (answer != DialogResult.Yes) return;
        Task.Run(async () =>
        {
            try
            {
                var staged = await Algosafe.Core.Updates.ReleaseRelay.DownloadAsync(release, manifest, Path.Combine(AgentConfig.AppData, "mises-a-jour"), _releases.Download);
                if (role == ReleaseWatcher.Role.Self) { _updates.InstallStaged(staged, manifest); return; }
                var a = _agents.FirstOrDefault() ?? throw new InvalidOperationException("Aucun dossier ouvert : impossible de signer la validation.");
                var protector = PcIdentity.For(a.Identities);
                using var key = a.Identities.OpenOwn(protector);
                var endorsed = Algosafe.Core.Updates.ReleaseRelay.Endorse(manifest, key, People.Name(protector.CurrentUserSid));
                var trusted = _updates.Trusted();
                Algosafe.Core.Updates.ReleaseRelay.Deploy(staged, endorsed, trusted, _updates.UpdatesDir);
                _log($"[Versions GitHub] Version {manifest.Version} validée et déployée dans {_updates.UpdatesDir}.");
                _ui.Post(_ => _icon.ShowBalloonTip(10000, "Algosafe", $"Version {manifest.Version} déployée : les agents du partage l'installeront dans l'heure.", ToolTipIcon.Info), null);
                _updates.CheckNow(); // ce poste aussi
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or HttpRequestException or TaskCanceledException)
            {
                _log("[Versions GitHub] Déploiement impossible : " + ex);
                _ui.Post(_ => MessageBox.Show("La version n'a pas pu être installée : " + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning), null);
            }
        });
    }

    private void Updated(Algosafe.Core.Updates.UpdateManifest m)
    {
        _icon.ShowBalloonTip(10000, "Algosafe mis à jour", $"Version {m.Version} installée. {m.Notes}".Trim(), ToolTipIcon.Info);
        _log($"Redémarrage sur la version {m.Version}.");
        UpdateService.Restart();
        Dispose();
        Application.Exit();
    }

    /// <summary>Fichiers déposés en clair sur le partage : liste, et chiffrement immédiat pour les rédacteurs.</summary>
    private void ShowPlainFiles(FolderAgent a)
    {
        var list = string.Join("\n", a.PlainFiles.Take(15).Select(p => $"• {p.LogicalPath} ({p.Length:N0} o)")) + (a.PlainFiles.Count > 15 ? $"\n… et {a.PlainFiles.Count - 15} autre(s)" : "");
        var text = $"Ces fichiers ont été déposés directement sur le partage de « {a.Name} », sans chiffrement : quiconque a les droits du serveur peut les lire.\n\n{list}";
        if (!a.CanWrite) { MessageBox.Show(text + "\n\nVous êtes lecteur : prévenez un rédacteur ou un administrateur du dossier.", "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (MessageBox.Show(text + "\n\nLes chiffrer maintenant et retirer les copies en clair du partage ?", "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        Task.Run(() =>
        {
            try { var n = a.EncryptPlainFiles(); _ui.Post(_ => _icon.ShowBalloonTip(8000, "Algosafe", $"{n} fichier(s) chiffré(s) et retiré(s) du partage.", ToolTipIcon.Info), null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _log($"[{a.Name}] Chiffrement des fichiers en clair : {ex}");
                _ui.Post(_ => MessageBox.Show("Chiffrement impossible : " + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning), null);
            }
        });
    }

    private void CreateReport()
    {
        try
        {
            var zip = DiagnosticReport.Create(_config, Program.LogFile);
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{zip}\"");
            _icon.ShowBalloonTip(8000, "Algosafe", "Rapport créé sur le Bureau. Noms de fichiers, chemins et comptes y sont masqués : vous pouvez l'envoyer.", ToolTipIcon.Info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Rapport impossible : " + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Choix d'un fichier du dossier local, puis ses versions précédentes.</summary>
    private void ShowVersions(FolderAgent a)
    {
        using var pick = new OpenFileDialog
        {
            Title = $"Fichier de « {a.Name} » dont voir les versions",
            InitialDirectory = a.LocalPath, RestoreDirectory = true, CheckFileExists = true, DereferenceLinks = false,
        };
        if (pick.ShowDialog() != DialogResult.OK) return;
        var id = a.FileIdOf(pick.FileName);
        if (id is null)
        {
            MessageBox.Show($"Ce fichier n'appartient pas à « {a.Name} », ou n'est pas encore envoyé sur le partage.", "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var f = new VersionsForm(a, id.Value, Path.GetFileName(pick.FileName));
        f.ShowDialog();
    }

    /// <summary>Garde-fou : des éléments ont disparu du partage sans passer par la corbeille d'Algosafe.</summary>
    private void ConfirmHeld(FolderAgent a)
    {
        var text = $"{a.HeldDeletions} élément(s) de « {a.Name} » ont disparu du partage sans passer par la corbeille d'Algosafe.\n\n"
            + "Causes possibles : suppression directe sur le serveur, droits NTFS modifiés par erreur, restauration incomplète, ou rançongiciel.\n"
            + "Tant que vous ne confirmez pas, ils restent sur ce poste (les fichiers jamais ouverts restent des espaces réservés : "
            + "leur contenu est à récupérer dans une sauvegarde).\n\n"
            + "Ces suppressions étaient-elles voulues ?\n\nOui : les supprimer aussi de ce poste.\nNon : les garder et prévenir un administrateur du dossier.";
        if (MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Task.Run(() =>
        {
            try { a.ConfirmDeletions(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log($"[{a.Name}] Confirmation des suppressions : {ex}");
            }
        });
    }

    private const string Imposed = " — réglé par l'installateur";

    /// <summary>
    /// Relit les réglages du parc (au démarrage, puis toutes les heures) et les applique aux dossiers ouverts :
    /// hors ligne interdit, mode parano imposé ou interdit, durée hors ligne maximale.
    /// </summary>
    private void ApplyFleet(bool refreshMenu = true)
    {
        try
        {
            bool offDomainBefore = PcIdentity.OffDomainAllowed;
            var othersBefore = Algosafe.Agent.FleetService.OtherFleets.Select(f => f.Fingerprint).ToHashSet();
            var s = Algosafe.Agent.FleetService.Refresh(_config, _log);
            _fleet = s;
            _fleetRole = ComputeFleetRole();
            var fresh = Algosafe.Agent.FleetService.OtherFleets.Where(f => !othersBefore.Contains(f.Fingerprint)).ToList();
            if (_fleetRole == FleetRole.Installer && fresh.Count > 0)
                _ui.Post(_ => _icon.ShowBalloonTip(15000, "Algosafe — autre parc repéré",
                    $"Un autre parc Algosafe a été repéré ({fresh[0].Path}). Voir « Gérer le parc… » pour le rattacher au vôtre.", ToolTipIcon.Info), null);
            List<FolderAgent> agents;
            lock (_agents) agents = _agents.ToList();
            bool changed = false;
            foreach (var a in agents)
            {
                if (s.OfflineAllowed == false && a.KeepOffline) { a.KeepOffline = false; changed = true; }
                if (s.Paranoid is { } p && a.Paranoid != p)
                {
                    a.Paranoid = p;
                    changed = true;
                    if (p) Task.Run(() => a.PurgePlainCopiesNow("réglages du parc"));
                }
            }
            if (Algosafe.Agent.FleetService.Apply(_config, s)) changed = true;
            if (changed)
            {
                SaveConfig();
                _log("[Parc] Réglages appliqués aux dossiers : " + s.Describe());
                foreach (var a in agents) Task.Run(a.SyncNow);
            }
            if (offDomainBefore != PcIdentity.OffDomainAllowed)
                _ui.Post(_ => _icon.ShowBalloonTip(10000, "Algosafe", "L'installateur a changé le mode sans domaine : il s'appliquera au prochain démarrage de l'agent.", ToolTipIcon.Info), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _log("[Parc] " + ex.Message);
        }
        if (refreshMenu) _ui.Post(_ => Refresh(), null);
    }

    private FleetRole ComputeFleetRole()
    {
        if (_config.Folders.Count == 0) return FleetRole.None;
        var path = Algosafe.Agent.FleetService.PathFor(_config);
        var fleet = Algosafe.Agent.FleetService.Load(_config);
        if (fleet is not null) return fleet.Current.Installer(Algosafe.Agent.FleetService.CurrentSid(_config)) is not null ? FleetRole.Installer : FleetRole.None;
        return path is not null && !Algosafe.Core.Fleet.FleetDirectory.Exists(path) ? FleetRole.CanCreate : FleetRole.None;
    }

    /// <summary>Crée les réglages du parc : cette personne en devient le premier installateur.</summary>
    private void CreateFleet()
    {
        var a = _agents.FirstOrDefault();
        var path = Algosafe.Agent.FleetService.PathFor(_config);
        if (a is null || path is null) return;
        if (MessageBox.Show(
                "Devenir installateur du parc ?\n\n" +
                "• Vous pourrez imposer des réglages à tous les agents (mode sans domaine, hors ligne, mode parano, mises à jour), avec des exceptions par personne ;\n" +
                "• les nouvelles versions publiées sur GitHub vous seront annoncées, et celles que vous validez seront installées par tous les agents ;\n" +
                "• vous n'aurez accès à aucun dossier pour autant.\n\n" +
                "Chaque poste ne suit les réglages du parc qu'une fois leur empreinte saisie (assistant d'installation, « Réglages… » ou --parc-empreinte).\n\n" +
                $"Emplacement : {path}", "Algosafe — installateur", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            var protector = PcIdentity.For(a.Identities);
            using var key = a.Identities.OpenOwn(protector);
            var sid = protector.CurrentUserSid;
            var genesis = Algosafe.Core.Fleet.FleetRules.Create(key, sid, People.Name(sid));
            var fleet = Algosafe.Core.Fleet.FleetDirectory.Create(path, genesis, PinStore.Default());
            _log($"[Parc] Réglages du parc créés dans {path} ; installateur : {People.Name(sid)}.");
            using (var f = new FleetFingerprintDialog(fleet)) f.ShowDialog();
            ApplyFleet();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or System.Security.Cryptography.CryptographicException)
        {
            _log("[Parc] Création impossible : " + ex);
            MessageBox.Show("Les réglages du parc n'ont pas pu être créés : " + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ManageFleet()
    {
        var a = _agents.FirstOrDefault();
        if (a is null) return;
        try
        {
            var fleet = Algosafe.Agent.FleetService.Load(_config) ?? throw new InvalidOperationException("Réglages du parc introuvables.");
            using var form = new FleetForm(fleet, a.Identities, Algosafe.Agent.FleetService.Survey(_config, fleet));
            form.ShowDialog();
            ApplyFleet();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _log("[Parc] " + ex);
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void SetParanoid(FolderAgent a, bool on)
    {
        if (on && MessageBox.Show(
                "Mode parano pour « " + a.Name + " » :\n\n" +
                "• un fichier n'est déchiffré qu'à l'ouverture, et effacé de ce poste 2 minutes après sa fermeture (au lieu d'une heure) ;\n" +
                "• « Toujours conserver sur cet appareil » n'a plus d'effet ;\n" +
                "• « Disponible hors ligne » garde une copie chiffrée du dossier sur ce poste au lieu des fichiers en clair : sans réseau, " +
                "les fichiers s'ouvrent depuis cette copie (un peu plus lentement) ;\n" +
                "• au verrouillage de la session et à l'arrêt de l'agent, les copies en clair fermées sont effacées.\n\n" +
                "Un fichier modifié reste sur le poste jusqu'à son envoi. Activer ?",
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { Refresh(); return; }
        a.Paranoid = on;
        SaveConfig();
        _log($"[{a.Name}] Mode parano : {(on ? "oui" : "non")}");
        Task.Run(() => { a.SyncNow(); if (on) a.PurgePlainCopiesNow("activation"); });
        Refresh();
    }

    /// <summary>Durée hors ligne ; « sans limite » seulement après l'avertissement de la maquette.</summary>
    private void SetOfflineDays(FolderAgent a, int? days)
    {
        if (days == 0 && MessageBox.Show(
                "À savoir avant de supprimer la limite :\n\nSi quelqu'un vous retire l'accès, ce poste ne le saura qu'à votre prochaine connexion au partage. " +
                "En cas de vol du poste, les fichiers gardés ici ne sont protégés que par votre session Windows et BitLocker.\n\nSupprimer la limite pour « " + a.Name + " » ?",
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        a.Link.OfflineDays = days;
        SaveConfig();
        _log($"[{a.Name}] Durée hors ligne : {a.Link.OfflineLabel}");
        Refresh();
    }

    private void ShowShare(FolderAgent a)
    {
        try
        {
            using var form = new ShareForm(a.Name, a.Access(), a.MySid, () => Task.Run(a.SyncNow));
            form.ShowDialog();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show("Liste d'accès indisponible : " + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// Empreinte de la clé de signature de l'utilisateur, à lire de vive voix à l'administrateur qui l'ajoute.
    /// Si l'utilisateur n'a pas encore de clé, elle est créée dans l'annuaire du partage (aucun droit particulier).
    /// </summary>
    /// <summary>Vérification complète en arrière-plan ; le résultat s'affiche à la fin (problèmes détaillés dans le journal).</summary>
    private void VerifyFolder(FolderAgent a)
    {
        _icon.ShowBalloonTip(5000, "Algosafe", $"{a.Name} : vérification de toutes les signatures en cours…", ToolTipIcon.Info);
        Task.Run(() =>
        {
            string text;
            var icon = MessageBoxIcon.Information;
            try
            {
                var r = a.Verify();
                if (r is null) { text = "Partage injoignable : vérification impossible."; icon = MessageBoxIcon.Warning; }
                else
                {
                    text = $"{r.Files} fichier(s), {r.Versions} version(s) précédente(s), {r.TrashFiles} fichier(s) en corbeille et " +
                           $"{r.ActivityEntries} événement(s) d'activité vérifiés.\n\n";
                    if (r.Ok) text += "Aucun problème : toutes les signatures sont valides.";
                    else
                    {
                        icon = MessageBoxIcon.Warning;
                        text += $"{r.Problems.Count} problème(s) :\n" + string.Join("\n", r.Problems.Take(15).Select(p => "• " + p)) +
                                (r.Problems.Count > 15 ? $"\n… et {r.Problems.Count - 15} autre(s), voir le journal de l'agent." : "") +
                                "\n\nPrévenez un administrateur du dossier.";
                    }
                }
            }
            catch (Exception ex) { text = "Vérification interrompue : " + ex.Message; icon = MessageBoxIcon.Warning; }
            _ui.Post(_ => MessageBox.Show(text, $"Algosafe : {a.Name}", MessageBoxButtons.OK, icon), null);
        });
    }

    private void ShowMyFingerprint()
    {
        var store = _agents.Select(a => a.Identities).FirstOrDefault()
            ?? (_config.Directory is { } d ? new IdentityStore(d) : null);
        if (store is null)
        {
            MessageBox.Show("Aucun dossier relié : votre clé sera créée lors de l'ajout de votre premier dossier, ou avec « algosafe identite creer --annuaire <annuaire du partage> ».",
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            var protector = PcIdentity.For(store);
            var record = store.Find(protector.CurrentUserSid);
            if (record is null && PcIdentity.HasOffDomainIdentity)
                throw new IOException("Votre fiche n'a pas pu être publiée dans l'annuaire du partage (droits d'écriture ?).");
            if (record is null)
            {
                if (MessageBox.Show("Vous n'avez pas encore de clé de signature Algosafe. La créer maintenant ?", "Algosafe",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                record = store.Create(protector);
                _log("Clé de signature créée dans " + store.Directory);
            }
            var who = record.Name is { } n ? $"{n} ({record.Sid})\n\n" : "";
            MessageBox.Show($"{who}Votre empreinte :\n\n{FolderAccess.Fingerprint(record.PublicKey)}\n\nLisez-la de vive voix (ou en face à face) à l'administrateur " +
                            "du dossier qui vous ajoute. Ne l'envoyez pas par courriel.", "Algosafe — mon empreinte", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show("Clé de signature indisponible : " + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// Une utilisation de clé de récupération mérite une fenêtre, pas seulement une bulle (qui peut passer inaperçue).
    /// </summary>
    private void ShowNotices(FolderAgent a, IReadOnlyList<Algosafe.Core.Recovery.NoticeReport> notices, bool isNew)
    {
        if (notices.Count == 0) { MessageBox.Show($"Aucune clé de récupération n'a été utilisée sur « {a.Name} ».", "Algosafe"); return; }
        var lines = notices.TakeLast(15).Select(r => "• " + r.Describe());
        var header = isNew
            ? $"Une clé de récupération a été utilisée sur le dossier « {a.Name} », dont vous êtes administrateur :"
            : $"Utilisations des clés de récupération sur « {a.Name} » :";
        var footer = notices.Any(r => !r.Valid)
            ? "\n\nUn avis non vérifiable peut signaler une tentative de falsification : prévenez le responsable de service."
            : "\n\nSi cette utilisation n'était pas prévue, contactez le détenteur de la clé.";
        MessageBox.Show(header + "\n\n" + string.Join("\n", lines) + footer, "Algosafe — clé de récupération",
            MessageBoxButtons.OK, isNew ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        Refresh();
    }

    /// <summary>Mode parano : session verrouillée ou poste mis en veille, les copies en clair fermées sont effacées.</summary>
    private void PurgeParanoid(string why)
    {
        List<FolderAgent> agents;
        lock (_agents) agents = _agents.Where(x => x.Paranoid).ToList();
        if (agents.Count == 0) return;
        Task.Run(() =>
        {
            foreach (var a in agents)
                try { a.PurgePlainCopiesNow(why); } catch (Exception ex) { _log($"[{a.Name}] Effacement parano impossible : {ex.Message}"); }
        });
    }

    private void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.SessionLogoff
            or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)
            PurgeParanoid("session verrouillée");
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend) PurgeParanoid("mise en veille");
    }

    public void Dispose()
    {
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _updates.Dispose();
        _releases.Dispose();
        _fleetTimer.Dispose();
        _backup.Dispose();
        foreach (var a in _agents) { try { a.Dispose(); } catch (Exception ex) { _log("Arrêt : " + ex.Message); } }
        _agents.Clear();
        _icon.Visible = false;
        _icon.Dispose();
    }
}
