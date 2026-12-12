using System.Diagnostics;
using System.Runtime.InteropServices;
using Algosafe.Core.Keys;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows10.0.16299")]

namespace Algosafe.Agent;

/// <summary>
/// Agent Algosafe : icône dans la zone de notification, un dossier local par dossier chiffré du partage.
///
///   algosafe-agent                                  copie téléchargée : assistant d'installation ; copie installée : démarre l'agent
///   algosafe-agent demarrer                         démarre l'agent sans l'installer (essais)
///   algosafe-agent installer [--services "\\serveur\partage\.algosafe-services" --empreinte <hex>] [--parc "\\serveur\partage\.algosafe-parc" --parc-empreinte <hex>]
///                            [--dossier-local <chemin>] [--sans-domaine oui|non] [--demarrage-auto oui|non] [--bureau oui] [--forcer]
///                                                   installe dans %LOCALAPPDATA%\Algosafe\programme et lance à l'ouverture de session
///   algosafe-agent desinstaller                     retire le programme et le lancement automatique (garde identité, clés et partage)
///   algosafe-agent installer --tous-les-comptes [--services … --empreinte …] [--parc … --parc-empreinte …] [--sans-domaine …] [--demarrage-auto …] [--bureau oui]
///                                                   (administrateur) chaque compte du PC reçoit Algosafe à sa prochaine session
///   algosafe-agent desinstaller --tous-les-comptes  (administrateur) retire cette installation (les comptes gardent la leur)
///   algosafe-agent ajouter "\\serveur\partage\Cardio" [nom local] [--hors-ligne]
///   algosafe-agent retirer "nom local"
///   algosafe-agent hors-ligne "nom local" oui|non [--jours 7|14|30|illimite]
///   algosafe-agent parano "nom local" oui|non
///   algosafe-agent icone-partage oui|non            icône « dossier Algosafe » aussi sur les dossiers du partage (non par défaut)
///   algosafe-agent partage-transparent oui|non      dossier du partage ouvert en clair dans l'Explorateur, avec l'icône (non par défaut)
///   algosafe-agent explorateur "<dossier>"          clic droit « Ajouter à Algosafe… » de l'Explorateur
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
        // Fiche d'identité du compte : clé mémorisée sur le poste, fiche fabriquée ou remplacée dans l'annuaire refusée.
        IdentityStore.Guard = new OwnIdentityGuard(PinStore.Default(), IdentityFileAcl.OwnerOf, IdentityFileAcl.Harden);
        // Redémarrage après une mise à jour : attendre la fin de l'ancien agent (il tient le verrou de session).
        if (args.Length == 2 && args[0] == "--attendre" && int.TryParse(args[1], out var pid))
        {
            try { using var old = Process.GetProcessById(pid); old.WaitForExit(30_000); } catch (ArgumentException) { }
            args = [];
        }
        bool setup = args.Length == 0 && !Installer.IsInstalledCopy;
        if (args is ["demarrer"]) args = [];
        // Raccourci du menu Démarrer ou du Bureau : si l'agent tourne déjà, on le signale au lieu de ne rien faire.
        bool fromShortcut = args is [Startup.ShortcutArgument];
        if (fromShortcut) args = [];
        if (args is [ExplorerMenu.Command, var fromExplorer]) return FromExplorer(fromExplorer);
        if (args is [ExplorerMenu.RemoveCommand, var toDecrypt]) return FromExplorer(ExplorerMenu.RemovePrefix + toDecrypt);
        if (args is [ExplorerMenu.RenameCommand, var toRename]) return FromExplorer(ExplorerMenu.RenamePrefix + toRename);
        if (args is [MachineInstall.SessionArgument]) return MachineInstall.Session(RunCommand, Log);
        if (args.Length > 0) return RunCommand(args);
        if (setup) return RunSetup();

        // Toute erreur au démarrage doit laisser une trace. Main ne touche pas à Windows Forms : si son
        // chargement échoue, l'erreur survient dans RunTray, après l'écriture du journal.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Fatal(e.ExceptionObject as Exception);
        try
        {
            Log($"Démarrage de l'agent {Version} (Windows {Environment.OSVersion.Version}, {Environment.ProcessPath}).");
            return RunTray(fromShortcut);
        }
        catch (Exception ex)
        {
            Fatal(ex);
            return 1;
        }
    }

    /// <summary>
    /// Clic droit « Ajouter à Algosafe » : le dossier va à l'agent lancé, qui ouvre la fenêtre adaptée.
    /// Si aucun agent ne tourne, ce processus devient l'agent et ouvre la fenêtre une fois les dossiers ouverts.
    /// </summary>
    private static int FromExplorer(string path)
    {
        if (ExplorerMenu.SendToRunningAgent(path, TimeSpan.FromSeconds(1))) return 0;
        // Un agent démarre peut-être (verrou pris, canal pas encore ouvert) : on lui laisse quelques secondes.
        if (Mutex.TryOpenExisting(@"Local\Algosafe-agent", out var running))
        {
            running.Dispose();
            if (ExplorerMenu.SendToRunningAgent(path, TimeSpan.FromSeconds(15))) return 0;
            ApplicationConfiguration.Initialize();
            MessageBox.Show(T("Algosafe est lancé mais ne répond pas. Quittez-le (icône près de l'horloge) puis réessayez.",
                              "Algosafe is running but does not answer. Quit it (icon next to the clock) and try again."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Fatal(e.ExceptionObject as Exception);
        try
        {
            Log($"Démarrage de l'agent {Version} depuis le clic droit de l'Explorateur.");
            return RunTray(fromExplorer: path);
        }
        catch (Exception ex)
        {
            Fatal(ex);
            return 1;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int RunTray(bool fromShortcut = false, string? fromExplorer = null)
    {
        using var mutex = new Mutex(true, @"Local\Algosafe-agent", out bool first);
        if (!first)
        {
            Log("Un agent est déjà lancé dans cette session : arrêt.");
            if (fromShortcut)
            {
                ApplicationConfiguration.Initialize();
                MessageBox.Show(T("Algosafe est déjà démarré : son icône est près de l'horloge (cliquez sur ^ si elle est masquée).",
                                  "Algosafe is already running: its icon is next to the clock (click ^ if it is hidden)."),
                    "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return 0;
        }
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
        if (fromExplorer is not null)
        {
            // Une fois la boucle de messages lancée : la fenêtre s'ouvre comme depuis le menu de l'icône.
            EventHandler? once = null;
            once = (_, _) => { Application.Idle -= once; tray.AddFromExplorer(fromExplorer); };
            Application.Idle += once;
        }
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
            // Même argument que le raccourci : si l'agent tourne déjà, il le dit au lieu de ne rien faire.
            Process.Start(new ProcessStartInfo(Installer.InstalledAgent, Startup.ShortcutArgument) { UseShellExecute = true });
            return 0;
        }
        try
        {
            Log($"Assistant d'installation de l'agent {Version} (installée : {installed?.ToString() ?? "aucune"}).");
            ApplicationConfiguration.Initialize();
            var config = AgentConfig.Load();
            using var dlg = new SetupDialog(config, install: true, installed);
            if (dlg.ShowDialog() != DialogResult.OK) return 1;
            MessageBox.Show(T("Algosafe est installé et démarré : son icône est près de l'horloge (cliquez sur ^ si elle est masquée).\n\n" +
                            "Ajoutez ou créez vos dossiers par le menu de cette icône. Vous pouvez supprimer le fichier téléchargé.",
                            "Algosafe is installed and running: its icon is next to the clock (click ^ if it is hidden).\n\n" +
                            "Add or create your folders from this icon's menu. You can delete the downloaded file."),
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

    /// <summary>Version affichée (0.5.1 plutôt que 0.5.1.0).</summary>
    internal static string ShortVersion => typeof(Program).Assembly.GetName().Version is { } v ? v.ToString(3) : "?";

    private static void Fatal(Exception? ex)
    {
        try { Log("ERREUR FATALE : " + ex); } catch { }
        try { ShowError(ex); } catch { }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ShowError(Exception? ex)
        => MessageBox.Show(T($"L'agent Algosafe s'est arrêté sur une erreur :\n\n{ex?.Message}\n\nDétail dans {LogPath}", $"The Algosafe agent stopped on an error:\n\n{ex?.Message}\n\nDetails in {LogPath}"),
            "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Error);

    /// <summary>
    /// Ouvre chaque dossier relié comme le ferait l'agent, synchronise une fois et affiche le résultat dans la console.
    /// À lancer agent arrêté (une seule connexion par racine Cloud Files).
    /// </summary>
    private static int Diagnose(AgentConfig config)
    {
        Console.WriteLine(T($"Agent {Version}, Windows {Environment.OSVersion.Version}, dossier local racine : {config.Root}", $"Agent {Version}, Windows {Environment.OSVersion.Version}, local root folder: {config.Root}"));
        if (config.Folders.Count == 0) { Console.WriteLine(T("Aucun dossier relié.", "No linked folder.")); return 1; }
        int failures = 0;
        foreach (var link in config.Folders)
        {
            Console.WriteLine($"--- {link.LocalName} ({link.SharePath})");
            try
            {
                using var agent = new FolderAgent(link, config, null, m => { Console.WriteLine("  " + m); Log(m); });
                Console.WriteLine(T("  Racine Cloud Files enregistrée et connectée : ", "  Cloud Files root registered and connected: ") + agent.LocalPath);
                agent.SyncNow();
                Console.WriteLine(T("  Statut : ", "  Status: ") + agent.LastStatus);
                foreach (var f in new DirectoryInfo(agent.LocalPath).EnumerateFileSystemInfos())
                    Console.WriteLine($"  local : {f.Name}  [{f.Attributes}]");
                if (agent.LastStatus != FolderAgent.UpToDate) failures++;
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine(T("  ÉCHEC : ", "  FAILED: ") + ex);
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
                    if (!FolderJournal.Exists(share)) throw new InvalidOperationException(T("Ce dossier n'est pas un dossier Algosafe : créez-le d'abord avec algosafe dossier creer.", "This is not an Algosafe folder: create it first with algosafe dossier creer."));
                    var name = args.Length >= 3 && !args[2].StartsWith("--") ? args[2] : Path.GetFileName(share.TrimEnd('\\', '/'));
                    if (config.Folders.Any(f => string.Equals(f.LocalName, name, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException(T($"Un dossier local « {name} » existe déjà.", $"A local folder \"{name}\" already exists."));
                    // Vérifie tout de suite que le compte peut ouvrir le dossier.
                    Guid folderId;
                    var shareIdentities = ShareLayout.Identities(config, share);
                    using (var test = Algosafe.Core.Sync.SecureFolder.Open(share, PcIdentity.For(shareIdentities), shareIdentities, PinStore.Default()))
                    {
                        Console.WriteLine(T($"Accès vérifié ({(test.CanWrite ? "lecture et écriture" : "lecture seule")}).", $"Access checked ({(test.CanWrite ? "read and write" : "read only")})."));
                        folderId = test.Journal.Current.FolderId;
                    }
                    config.Folders.Add(new FolderLink(share, name) { FolderId = folderId, Offline = args.Contains("--hors-ligne") });
                    config.Save();
                    EnableAutostart();
                    Console.WriteLine(T($"Dossier ajouté : {Path.Combine(config.Root, name)}", $"Folder added: {Path.Combine(config.Root, name)}"));
                    Console.WriteLine(T("Relancez l'agent (icône près de l'horloge, Quitter, puis algosafe-agent) pour l'activer.", "Restart the agent (icon next to the clock, Quit, then algosafe-agent) to activate it."));
                    return 0;
                }
                case "retirer" when args.Length >= 2:
                {
                    var link = config.Folders.FirstOrDefault(f => string.Equals(f.LocalName, args[1], StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException(T($"Aucun dossier local « {args[1]} ».", $"No local folder \"{args[1]}\"."));
                    config.Folders.Remove(link);
                    config.Save();
                    try { CloudFiles.SyncRoot.Unregister(Path.Combine(config.Root, link.LocalName)); } catch (IOException) { }
                    link.DeleteMirror();
                    try { FolderIcon.Remove(Path.Combine(config.Root, link.LocalName)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    try { if (link.FolderId is { } lid) ShareRedirect.RemoveJunction(lid); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    Console.WriteLine("Dossier retiré. Les fichiers chiffrés du partage ne sont pas touchés ; vous pouvez supprimer le dossier local.");
                    return 0;
                }
                case "emplacement" when args.Length >= 3:
                {
                    // Dossier déplacé sur le partage (0.38.0) : nouveau chemin réseau, même identifiant exigé.
                    var link = config.Folders.FirstOrDefault(f => string.Equals(f.LocalName, args[1], StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException(T($"Aucun dossier local « {args[1]} ».", $"No local folder \"{args[1]}\"."));
                    var id = link.FolderId ?? throw new InvalidOperationException(T("Identifiant du dossier inconnu sur ce poste.", "Folder identifier unknown on this PC."));
                    var target = Path.GetFullPath(args[2]).TrimEnd('\\', '/');
                    if (!FolderJournal.Exists(target))
                    {
                        var found = Algosafe.Core.Sync.ShareMove.FindById([target], id);
                        if (found.Count != 1)
                            throw new InvalidOperationException(found.Count == 0 ? T("Dossier introuvable à cet endroit.", "Folder not found there.")
                                : T("Plusieurs copies trouvées : indiquez l'une d'elles.\n", "Several copies found: give one of them.\n") + string.Join("\n", found));
                        target = found[0];
                    }
                    else if (FolderJournal.FolderIdOnDisk(target) != id)
                        throw new InvalidOperationException(T("C'est un autre dossier Algosafe.", "This is another Algosafe folder."));
                    var moved = link with { SharePath = target };
                    FolderRelocation.FollowRelatedPaths(config, moved, link.SharePath, target, msg => Console.WriteLine(msg));
                    config.Folders[config.Folders.IndexOf(link)] = moved;
                    config.Save();
                    Console.WriteLine(T($"Emplacement réseau de « {link.LocalName} » : {target}", $"Network location of \"{link.LocalName}\": {target}"));
                    Console.WriteLine(T("Relancez l'agent pour l'appliquer.", "Restart the agent to apply it."));
                    return 0;
                }
                case "icone-partage" when args.Length >= 2:
                {
                    // Icône « dossier Algosafe » aussi sur les dossiers du partage (desktop.ini visible sur le serveur).
                    bool on = args[1] is "oui" or "on" or "1";
                    FolderIcon.OnShare = on;
                    if (on) foreach (var l in config.Folders) FolderIcon.ApplyTo(Path.Combine(config.Root, l.LocalName), l.SharePath, Log);
                    else FolderIcon.RemoveFromShares(config.Folders.Select(l => l.SharePath), Log);
                    Console.WriteLine(on ? T("Icône posée sur les dossiers du partage reliés à ce poste.", "Icon set on the share folders linked to this PC.")
                                         : T("Icône retirée des dossiers du partage reliés à ce poste.", "Icon removed from the share folders linked to this PC."));
                    return 0;
                }
                case "partage-transparent" when args.Length >= 2:
                {
                    // Dossier du partage « transparent » : raccourci de dossier de Windows vers la copie du poste.
                    bool on = args[1] is "oui" or "on" or "1";
                    if (ShareRedirect.Imposed is { } imposed && imposed != on)
                        throw new InvalidOperationException(T("Réglage imposé par l'installateur du parc.", "Setting enforced by the fleet installer."));
                    ShareRedirect.UserChoice = on;
                    foreach (var l in config.Folders)
                    {
                        if (on) { FolderIcon.EnsureIconFile(); ShareRedirect.ApplyTo(l, Path.Combine(config.Root, l.LocalName), Log); }
                        else try { if (Directory.Exists(l.SharePath)) ShareRedirect.RemoveFromShare(l.SharePath); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"{l.SharePath} : {ex.Message}"); }
                    }
                    Console.WriteLine(on ? T("Dossiers du partage reliés à ce poste rendus transparents (ils s'ouvrent en clair dans l'Explorateur).", "Share folders linked to this PC made transparent (they open in clear in Explorer).")
                                         : T("Dossiers du partage reliés à ce poste redevenus ordinaires.", "Share folders linked to this PC are ordinary again."));
                    return 0;
                }
                case "hors-ligne" when args.Length >= 3:
                {
                    var link = config.Folders.FirstOrDefault(f => string.Equals(f.LocalName, args[1], StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException(T($"Aucun dossier local « {args[1]} ».", $"No local folder \"{args[1]}\"."));
                    link.Offline = args[2] is "oui" or "on" or "1";
                    var j = Array.IndexOf(args, "--jours");
                    if (j > 0 && j + 1 < args.Length)
                        link.OfflineDays = args[j + 1] switch { "7" => null, "14" => 14, "30" => 30, "illimite" or "sans-limite" => 0,
                            _ => throw new ArgumentException(T("Durée : 7, 14, 30 ou illimite.", "Duration: 7, 14, 30 or illimite.")) };
                    config.Save();
                    Console.WriteLine(T($"« {link.LocalName} » : disponible hors ligne {(link.Offline ? "oui" : "non")}, durée {link.OfflineLabel}. Relancez l'agent pour l'appliquer (ou utilisez le menu de l'icône).", $"\"{link.LocalName}\": available offline {(link.Offline ? "yes" : "no")}, duration {link.OfflineLabel}. Restart the agent to apply it (or use the icon menu)."));
                    return 0;
                }
                case "parano" when args.Length >= 3:
                {
                    var link = config.Folders.FirstOrDefault(f => string.Equals(f.LocalName, args[1], StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException(T($"Aucun dossier local « {args[1]} ».", $"No local folder \"{args[1]}\"."));
                    link.Paranoid = args[2] is "oui" or "on" or "1";
                    config.Save();
                    Console.WriteLine(T($"« {link.LocalName} » : mode parano {(link.Paranoid ? "oui (aucune copie en clair gardée sur ce poste ; hors ligne = copie chiffrée)" : "non")}. Relancez l'agent pour l'appliquer (ou utilisez le menu de l'icône).", $"\"{link.LocalName}\": paranoid mode {(link.Paranoid ? "on (no plaintext copy kept on this PC; offline = encrypted copy)" : "off")}. Restart the agent to apply it (or use the icon menu)."));
                    return 0;
                }
                case "diagnostic":
                    return Diagnose(config);
                case "rapport":
                {
                    var zip = DiagnosticReport.Create(config, LogPath, args.Length >= 2 ? args[1] : null);
                    Console.WriteLine(T($"Rapport créé (noms, chemins, SID et codes masqués) : {zip}", $"Report created (names, paths, SIDs and codes masked): {zip}"));
                    return 0;
                }
                case "installer" when args.Contains(MachineInstall.Option):
                    return MachineInstall.Install(args, Console.WriteLine);
                case "desinstaller" when args.Contains(MachineInstall.Option):
                    return MachineInstall.Uninstall(Console.WriteLine);
                case "installer":
                {
                    if (OptionValue(args, "--dossier-local") is { } root)
                    {
                        if (config.Folders.Count > 0) throw new InvalidOperationException(T("Des dossiers sont déjà reliés : le dossier local ne peut pas changer.", "Folders are already linked: the local folder cannot change."));
                        config.LocalRoot = SetupDialog.CheckRoot(root);
                        config.Save();
                    }
                    if (OptionValue(args, "--parc-empreinte") is { } fleetFingerprint)
                        FleetService.Pin(config, OptionValue(args, "--parc"), fleetFingerprint, Console.WriteLine);
                    else if (OptionValue(args, "--parc") is not null) throw new ArgumentException(T("--parc demande aussi --parc-empreinte (donnée par l'installateur).", "--parc also requires --parc-empreinte (given by the installer)."));
                    if (OptionValue(args, "--sans-domaine") is { } off)
                    {
                        if (PcIdentity.OffDomainImposedBy is { } by) Console.WriteLine(T($"Mode sans domaine réglé par {by} : option ignorée.", $"No-domain mode set by {by}: option ignored."));
                        else PcIdentity.SetOffDomainAllowed(off is not ("non" or "no" or "0"));
                    }
                    if (OptionValue(args, "--demarrage-auto") is { } auto)
                    {
                        if (Startup.AutoStartImposedBy is { } by) Console.WriteLine(T($"Lancement automatique réglé par {by} : option ignorée.", $"Automatic start set by {by}: option ignored."));
                        else Startup.SetAutoStart(auto is not ("non" or "no" or "0"));
                    }
                    return Installer.Install(args.Contains("--forcer"), Console.WriteLine, OptionValue(args, "--services"), OptionValue(args, "--empreinte"),
                        desktopShortcut: OptionValue(args, "--bureau") is "oui" or "yes" or "1");
                }
                case "desinstaller":
                    return args.Contains("--fenetre") ? Installer.UninstallWithWindow(config) : Installer.Uninstall(config, Console.WriteLine);
                case "sauvegarde" when args.Length >= 2:
                {
                    config.Backup = args[1] is "non" or "aucun" ? null : Path.GetFullPath(args[1]);
                    config.Save();
                    Console.WriteLine(config.Backup is null ? T("Sauvegarde automatique désactivée.", "Automatic backup disabled.")
                        : T($"Sauvegarde quotidienne sur {config.Backup} dès que le disque est branché. Relancez l'agent pour l'appliquer.",
                            $"Daily backup to {config.Backup} whenever the disk is plugged in. Restart the agent to apply it."));
                    return 0;
                }
                case "liste":
                    foreach (var f in config.Folders) Console.WriteLine($"{f.LocalName,-25} {f.SharePath}{(f.Offline ? T("  (hors ligne)", "  (offline)") : "")}{(f.Paranoid ? "  (parano)" : "")}");
                    if (config.Folders.Count == 0) Console.WriteLine(T("Aucun dossier. Utilisez : algosafe-agent ajouter <dossier du partage>", "No folder. Use: algosafe-agent ajouter <share folder>"));
                    return 0;
                default:
                    Console.WriteLine("Usage : algosafe-agent [installer [--services <liste> --empreinte <hex>] [--parc <dossier> --parc-empreinte <hex>] [--demarrage-auto oui|non] [--bureau oui] [--forcer] | desinstaller | ajouter <dossier du partage> [nom local] [--hors-ligne] | retirer <nom local> | emplacement <nom local> <nouveau chemin> | hors-ligne <nom local> oui|non | parano <nom local> oui|non | icone-partage oui|non | partage-transparent oui|non | sauvegarde <disque>|non | liste | diagnostic | rapport [dossier]]");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(T("Erreur : ", "Error: ") + ex.Message);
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
    internal static void EnableAutostart() => Startup.ApplyAutoStart();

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
internal sealed partial class TrayApp : IDisposable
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
    private readonly IDisposable _explorer;
    private bool _explorerBusy;
    private string _iconVariant = FolderIcon.Variant;
    private bool _shareRedirect = ShareRedirect.Enabled;

    public TrayApp(AgentConfig config, Action<string> log)
    {
        _log = log;
        _config = config;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _icon = new NotifyIcon { Icon = AppIcons.TrayMain, Text = $"Algosafe {Program.ShortVersion}", Visible = true };
        _icon.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowDashboard(); };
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
        // Dossier local partagé avec un autre compte du PC (choisi avant 0.32.0, ou changé à la main) : prévenir.
        var rootProblem = LocalRootGuard.Problem(config.Root);
        if (rootProblem is not null) log($"Dossier local {config.Root} : {rootProblem}");
        SaveConfig(); // identifiants des dossiers, pour démarrer plus tard sans le partage
        _updates = new UpdateService(config, log, m => _ui.Post(_ => Updated(m), null));
        UpdateService.CleanUpAfterStart(log); // copies des versions installées et anciens exécutables
        _releases = new ReleaseWatcher(config, log, (r, m, role) => _ui.Post(_ => AnnounceRelease(r, m, role), null));
        _backup = new BackupService(config, () => { lock (_agents) return _agents.ToList(); }, log,
            (title, text, icon) => _ui.Post(_ => _icon.ShowBalloonTip(10000, title, text, icon), null));
        Startup.EnsureStartMenuShortcut(_log);
        Installer.RefreshUninstallEntry(_log);
        ExplorerMenu.Refresh(_log, _config.Root);
        NavigationPane.Refresh(_config.Root, _log);
        _explorer = ExplorerMenu.Listen(p => _ui.Post(_ => AddFromExplorer(p), null), _log);
        ApplyFleet(refreshMenu: false);
        _fleetTimer = new System.Threading.Timer(_ => { ApplyFleet(); PublishSoon(); }, null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Refresh();
        PublishSoon();
        CheckRoaming(dialog: config.Folders.Count == 0);
        _ui.Post(_ => OfferCertificationCode(), null);
        // Une bulle peut passer inaperçue (mode Ne pas déranger) : un dossier qui ne s'ouvre pas mérite une fenêtre.
        if (failed.Count > 0)
            MessageBox.Show(T("Ces dossiers n'ont pas pu être ouverts :\n\n", "These folders could not be opened:\n\n") + string.Join("\n", failed) + T("\n\nDétail dans le journal (menu de l'icône).", "\n\nDetails in the log (icon menu)."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        if (rootProblem is not null)
            MessageBox.Show(T($"Dossier local d'Algosafe ({config.Root}) :\n\n{rootProblem}\n\nChangez-le dans Réglages, Dossiers et Explorateur, après avoir détaché vos dossiers.",
                              $"Algosafe local folder ({config.Root}):\n\n{rootProblem}\n\nChange it in Settings, Folders and Explorer, after detaching your folders."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private FolderAgent StartAgent(FolderLink link)
    {
        var agent = new FolderAgent(link, _config, null, _log);
        agent.StatusChanged += () => _ui.Post(_ => Refresh(), null);
        agent.Notify += (title, text) => _ui.Post(_ => _icon.ShowBalloonTip(10000, title, text, ToolTipIcon.Warning), null);
        agent.NoticeRaised += (a, fresh) => _ui.Post(_ => ShowNotices(a, fresh, isNew: true), null);
        agent.Decrypted += (a, mark) => _ui.Post(_ => OnDecrypted(a, mark), null);
        agent.RelocationNeeded += (a, r) => _ui.Post(_ => Relocate(a, r), null);
        link.LastName ??= Path.GetFileName(link.SharePath.TrimEnd('\\', '/'));
        lock (_agents) _agents.Add(agent);
        // Le partage peut être lent ou absent : l'icône est posée à côté, sans retenir l'ouverture.
        Task.Run(() =>
        {
            try { if (FolderIcon.EnsureIconFile()) FolderIcon.ApplyTo(agent.LocalPath, link.SharePath, _log); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Icône de dossier : " + ex.Message); }
            ShareRedirect.ApplyTo(link, agent.LocalPath, _log);
            RememberServices(agent);
        });
        return agent;
    }

    /// <summary>Relie un dossier sans redémarrer l'agent.</summary>
    private void AddLink(FolderLink link, bool open = true)
    {
        bool first = _config.Folders.Count == 0;
        _config.Folders.Add(link);
        SaveConfig();
        Program.EnableAutostart();
        try
        {
            var agent = StartAgent(link);
            _log($"[{link.LocalName}] Dossier relié.");
            Refresh();
            if (open) System.Diagnostics.Process.Start(new ProcessStartInfo(agent.ExplorerPath) { UseShellExecute = true });
            // Premier dossier d'un nouveau poste : l'annuaire est maintenant connu, les autres dossiers de la personne aussi.
            if (first && !_recovering) CheckRoaming(dialog: true);
        }
        catch (Exception ex)
        {
            _log($"[{link.LocalName}] Ouverture impossible : {ex}");
            MessageBox.Show(T($"Le dossier a été ajouté mais ne s'ouvre pas :\n\n{ex.Message}", $"The folder was added but does not open:\n\n{ex.Message}"), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// Clic droit « Ajouter à Algosafe » sur un dossier : dossier Algosafe (ou rangé dans l'un d'eux) → le relier à ce poste ;
    /// dossier ordinaire → le chiffrer sur place, ou y créer un dossier sécurisé. Rien n'est fait sans confirmation.
    /// </summary>
    internal void AddFromExplorer(string raw)
    {
        if (_explorerBusy) { _icon.ShowBalloonTip(5000, "Algosafe", T("Une fenêtre d'ajout est déjà ouverte.", "An add window is already open."), ToolTipIcon.Info); return; }
        _explorerBusy = true;
        try { AddFromExplorerCore(raw); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                       or InvalidOperationException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            _log($"Clic droit de l'Explorateur ({raw}) : {ex}");
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _explorerBusy = false; }
    }

    private static bool SameOrUnder(string path, string dir)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        var d = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
    }

    private void AddFromExplorerCore(string raw)
    {
        if (raw.StartsWith(ExplorerMenu.RemovePrefix, StringComparison.Ordinal)) { RemoveFromExplorer(raw[ExplorerMenu.RemovePrefix.Length..]); return; }
        if (raw.StartsWith(ExplorerMenu.RenamePrefix, StringComparison.Ordinal)) { RenameFromExplorer(raw[ExplorerMenu.RenamePrefix.Length..]); return; }
        var path = InstallKitDialog.UncPath(raw.Trim().Trim('"'));
        _log($"Clic droit de l'Explorateur : {FolderAgent.Names.Of(path)}");
        if (SameOrUnder(path, _config.Root) || SameOrUnder(path, AgentConfig.AppData))
        {
            MessageBox.Show(T("Ce dossier fait déjà partie d'Algosafe sur ce poste.", "This folder is already part of Algosafe on this PC."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException(T($"Dossier introuvable : {path}", $"Folder not found: {path}"));

        // Dossier Algosafe, ou dossier rangé dans un dossier Algosafe : on relie ce dernier.
        if (Core.Sync.FolderImport.EnclosingAlgosafeFolder(path) is { } algosafe)
        {
            var linked = _config.Folders.FirstOrDefault(f => string.Equals(Path.GetFullPath(f.SharePath).TrimEnd('\\'), algosafe, StringComparison.OrdinalIgnoreCase));
            FolderAgent? running;
            lock (_agents) running = linked is null ? null : _agents.FirstOrDefault(a => a.Link == linked);
            if (running is not null) { Process.Start(new ProcessStartInfo(running.ExplorerPath) { UseShellExecute = true }); return; }
            using var add = new AddFolderDialog(_config, algosafe);
            if (add.ShowDialog() == DialogResult.OK && add.Link is { } link) AddLink(link);
            return;
        }

        // Dossier ordinaire : le chiffrer sur place, ou créer un dossier sécurisé dedans.
        Core.Sync.FolderImport.Survey survey;
        var cursor = Cursor.Current;
        Cursor.Current = Cursors.WaitCursor;
        try { survey = Core.Sync.FolderImport.Inspect(path); }
        finally { Cursor.Current = cursor; }
        var name = Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : path;
        var encrypt = new TaskDialogCommandLinkButton(T("Chiffrer ce dossier", "Encrypt this folder"),
            survey.Blockers.Count > 0 ? string.Join("\n", survey.Blockers)
            : survey.Files == 0 ? T("Le dossier est vide. Il devient un dossier Algosafe à son emplacement actuel, dont vous êtes propriétaire.", "The folder is empty. It becomes an Algosafe folder where it is, owned by you.")
            : T($"Ses {survey.Files} fichier(s) ({FormatSize(survey.Bytes)}) sont chiffrés sur place. Le dossier garde son emplacement et devient un dossier Algosafe dont vous êtes propriétaire.",
                $"Its {survey.Files} file(s) ({FormatSize(survey.Bytes)}) are encrypted in place. The folder keeps its location and becomes an Algosafe folder owned by you."))
        { Enabled = survey.Blockers.Count == 0 };
        var inside = new TaskDialogCommandLinkButton(T("Créer un dossier sécurisé à l'intérieur", "Create a secure folder inside"),
            T("Un nouveau dossier Algosafe, vide, rangé dans celui-ci. Le reste du dossier n'est pas touché.", "A new, empty Algosafe folder inside this one. The rest of the folder is not touched."));
        var page = new TaskDialogPage
        {
            Caption = "Algosafe",
            Heading = T($"« {name} » n'est pas un dossier Algosafe", $"\"{name}\" is not an Algosafe folder"),
            Text = path,
            Icon = new TaskDialogIcon(AppIcons.Main),
            AllowCancel = true,
            Buttons = { encrypt, inside, TaskDialogButton.Cancel },
        };
        var choice = TaskDialog.ShowDialog(page, TaskDialogStartupLocation.CenterScreen);
        if (choice == inside)
        {
            using var create = new CreateFolderDialog(_config, parent: path);
            if (create.ShowDialog() != DialogResult.OK || create.Link is not { } created) return;
            if (create.PersonalCode is { } c) { using var d = new PersonalCodeDialog(c); d.ShowDialog(); }
            AddLink(created);
            return;
        }
        if (choice != encrypt) return;
        if (survey.Files > 0 && MessageBox.Show(
                T("Avant de chiffrer :\n\n" +
                  "• Les personnes qui ouvrent aujourd'hui ce dossier ne pourront plus lire ses fichiers : ajoutez-les ensuite comme membres (menu « Partager »).\n" +
                  "• Les fichiers ouverts ailleurs restent en clair ; Algosafe les signalera pour les chiffrer plus tard.\n" +
                  "• Les anciennes copies en clair peuvent rester dans les « Versions précédentes » et les sauvegardes du serveur.\n\nContinuer ?",
                  "Before encrypting:\n\n" +
                  "• People who open this folder today will no longer be able to read its files: add them afterwards as members (\"Share\" menu).\n" +
                  "• Files open elsewhere stay unencrypted; Algosafe will flag them so you can encrypt them later.\n" +
                  "• Old plaintext copies may remain in the server's \"Previous versions\" and backups.\n\nContinue?"),
                T("Chiffrer un dossier existant", "Encrypt an existing folder"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        using var secure = new CreateFolderDialog(_config, existing: path);
        if (secure.ShowDialog() != DialogResult.OK || secure.Link is not { } link2) return;
        if (secure.PersonalCode is { } code) { using var d = new PersonalCodeDialog(code); d.ShowDialog(); }
        Core.Sync.FolderImport.Result? result = null;
        Exception? error = null;
        bool stopped = false;
        if (survey.Files > 0)
        {
            using var import = new ImportForm(_config, path);
            import.ShowDialog();
            (result, error, stopped) = (import.Result, import.Error, import.Stopped);
        }
        AddLink(link2);
        if (result is null && error is null) return;
        var lines = new List<string>();
        if (result is not null)
        {
            lines.Add(T($"{result.Encrypted} fichier(s) chiffré(s) ({FormatSize(result.Bytes)}).", $"{result.Encrypted} file(s) encrypted ({FormatSize(result.Bytes)})."));
            if (result.Failed.Count > 0)
            {
                lines.Add(T($"\nRestés en clair ({result.Failed.Count}) :", $"\nLeft unencrypted ({result.Failed.Count}):"));
                lines.AddRange(result.Failed.Take(10).Select(f => $"• {f.Path} : {f.Reason}"));
                if (result.Failed.Count > 10) lines.Add(T($"… et {result.Failed.Count - 10} autre(s) (détail dans le journal).", $"… and {result.Failed.Count - 10} more (details in the log)."));
                foreach (var f in result.Failed) _log($"[{link2.LocalName}] Resté en clair : {f.Path} ({f.Reason})");
            }
            if (result.NotDone > 0) lines.Add(T($"\nArrêté : {result.NotDone} fichier(s) pas encore chiffré(s).", $"\nStopped: {result.NotDone} file(s) not yet encrypted."));
            if (result.Failed.Count > 0 || result.NotDone > 0)
                lines.Add(T("\nAlgosafe les signale dans le menu de l'icône (« fichiers en clair ») : vous pourrez les chiffrer d'un clic.", "\nAlgosafe flags them in the icon menu (\"unencrypted files\"): you can encrypt them in one click."));
        }
        if (error is not null) lines.Add(T("\nChiffrement interrompu : ", "\nEncryption interrupted: ") + error.Message);
        lines.Add(T("\nPensez à ajouter les membres du dossier (menu « Partager »).", "\nRemember to add the folder's members (\"Share\" menu)."));
        _log($"[{link2.LocalName}] Dossier chiffré sur place : {result?.Encrypted ?? 0} fichier(s), {result?.Failed.Count ?? 0} resté(s) en clair{(stopped ? ", arrêté" : "")}.");
        MessageBox.Show(string.Join("\n", lines), T("Dossier chiffré", "Folder encrypted"), MessageBoxButtons.OK,
            (result?.Failed.Count ?? 1) > 0 || error is not null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
    }

    /// <summary>Variante d'icône changée (réglages ou parc) : nouvelle icône sur les dossiers reliés.</summary>
    internal void RefreshFolderIcons()
    {
        var variant = FolderIcon.Variant;
        if (variant == _iconVariant) return;
        _iconVariant = variant;
        List<(string, string)> folders;
        lock (_agents) folders = _agents.Select(a => (a.LocalPath, a.Link.SharePath)).ToList();
        _log($"Icône des dossiers : variante {variant.ToUpperInvariant()}.");
        Task.Run(() => FolderIcon.Reapply(folders, _log));
    }

    /// <summary>Option « dossier du partage transparent » changée (réglages ou parc) : posée ou retirée sur les dossiers reliés.</summary>
    internal void RefreshShareRedirect()
    {
        var on = ShareRedirect.Enabled;
        if (on == _shareRedirect) return;
        _shareRedirect = on;
        List<FolderAgent> agents;
        lock (_agents) agents = _agents.ToList();
        _log(on ? "Dossier du partage transparent : activé." : "Dossier du partage transparent : désactivé.");
        Task.Run(() =>
        {
            foreach (var a in agents)
            {
                if (on) ShareRedirect.ApplyTo(a.Link, a.LocalPath, _log);
                else try { if (Directory.Exists(a.Link.SharePath)) ShareRedirect.RemoveFromShare(a.Link.SharePath); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"Dossier transparent ({a.Name}) : {ex.Message}"); }
            }
        });
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 * 1024 => T($"{Math.Max(1, bytes / 1024):N0} Ko", $"{Math.Max(1, bytes / 1024):N0} KB"),
        < 1024L * 1024 * 1024 => T($"{bytes / (1024.0 * 1024):N1} Mo", $"{bytes / (1024.0 * 1024):N1} MB"),
        _ => T($"{bytes / (1024.0 * 1024 * 1024):N1} Go", $"{bytes / (1024.0 * 1024 * 1024):N1} GB"),
    };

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
        if (MessageBox.Show(T($"Retirer « {a.Name} » de cet ordinateur ?\n\nLes fichiers chiffrés du partage ne sont pas touchés ; le dossier local {a.LocalPath} " +
                            "ne sera plus synchronisé (vous pourrez le supprimer).",
                            $"Remove \"{a.Name}\" from this computer?\n\nThe encrypted files on the share are not touched; the local folder {a.LocalPath} " +
                            "will no longer be synchronised (you can delete it)."), "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Detach(a);
    }

    /// <summary>Arrête le dossier et l'oublie sur ce poste (sans question ; le dossier local reste).</summary>
    private void Detach(FolderAgent a)
    {
        lock (_agents) if (!_agents.Remove(a)) return;
        try { a.Dispose(); } catch (Exception ex) { _log("Arrêt : " + ex.Message); }
        try { CloudFiles.SyncRoot.Unregister(a.LocalPath); } catch (IOException ex) { _log("Désinscription : " + ex.Message); }
        a.Link.DeleteMirror();
        try { FolderIcon.Remove(a.LocalPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Icône de dossier : " + ex.Message); }
        try { if (a.Link.FolderId is { } lid) ShareRedirect.RemoveJunction(lid); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Lien du dossier transparent : " + ex.Message); }
        _config.Folders.RemoveAll(f => string.Equals(f.LocalName, a.Name, StringComparison.OrdinalIgnoreCase));
        SaveConfig();
        _log($"[{a.Name}] Dossier retiré de ce poste.");
        Refresh();
    }

    /// <summary>« Réglages… » : fenêtre à sections ; chaque changement s'applique tout de suite à l'agent en cours.</summary>
    internal void ShowSettings(string? section = null)
    {
        List<FolderAgent> Agents() { lock (_agents) return _agents.ToList(); }
        using var form = new SettingsForm(_config, new SettingsActions
        {
            FolderIcons = RefreshFolderIcons,
            TrayIcon = Refresh,
            ShareRedirect = RefreshShareRedirect,
            Fleet = () => Task.Run(() => ApplyFleet()),
            BackupNow = () => BackupNow(),
            Services = ShowServices,
            Folders = () => Agents().Select(a => (a.LocalPath, a.Link.SharePath)).ToList(),
            Protector = () => Agents().FirstOrDefault()?.Protector,
            Reset = ResetSettings,
        }, section);
        form.ShowDialog();
        PublishSoon(); // préférences changées : elles suivent la personne sur ses autres postes
        if (_restartAfterReset)
        {
            UpdateService.Restart(); // l'agent repart de zéro : listes, parc et identité relus
            Dispose();
            Application.Exit();
            return;
        }
        Refresh();
    }

    private bool _restartAfterReset;

    /// <summary>« Mes clés… » (0.22.0) : clés possédées, export individuel ou complet, remise de sa clé de signature.</summary>
    internal void ShowKeys()
    {
        var store = Algosafe.Agent.FleetService.Identities(_config);
        var sid = Algosafe.Agent.FleetService.CurrentSid(_config);
        var first = _agents.FirstOrDefault();
        var listPath = first is not null ? ShareLayout.ServicesPath(_config, first.Link.SharePath) : ShareLayout.RememberedServices(_config);
        IReadOnlyList<OwnedKey> Gather(IReadOnlyList<string> extra)
        {
            Algosafe.Core.Services.ServiceListRecord? list = null;
            Algosafe.Core.Fleet.FleetRecord? fleet = null;
            try
            {
                if (listPath is not null && Algosafe.Core.Services.ServiceDirectory.Exists(listPath) && Algosafe.Core.Services.ServiceDirectory.IsPinned(listPath, PinStore.Default()))
                    list = Algosafe.Core.Services.ServiceDirectory.LoadPinned(listPath, PinStore.Default()).Current;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Clés] " + ex.Message); }
            try { fleet = Algosafe.Agent.FleetService.Load(_config)?.Current; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Clés] " + ex.Message); }
            return KeyInventory.Gather(store, sid, list, fleet, PcIdentity.HasOffDomainIdentity ? PcIdentity.DefaultFile : null, KeyInventory.DefaultSearchFolders(extra));
        }
        using var form = new KeysForm(Gather, store);
        form.ShowDialog();
    }

    /// <summary>
    /// « Réinitialiser les réglages… » (0.21.0) : ce poste oublie liste des services, parc et empreintes ; au choix, la liste et
    /// le parc du partage sont mis de côté (par leur responsable / installateur) et la clé de signature de la personne est effacée.
    /// </summary>
    private bool ResetSettings(IWin32Window owner)
    {
        var store = Algosafe.Agent.FleetService.Identities(_config);
        string sid = Algosafe.Agent.FleetService.CurrentSid(_config);
        var first = _agents.FirstOrDefault();
        var listPath = first is not null ? ShareLayout.ServicesPath(_config, first.Link.SharePath) : ShareLayout.RememberedServices(_config);
        bool canList = false;
        try
        {
            if (listPath is not null && Algosafe.Core.Services.ServiceDirectory.Exists(listPath))
                canList = Algosafe.Core.Services.ServiceDirectory.IsPinned(listPath, PinStore.Default())
                          && Algosafe.Core.Services.ServiceDirectory.LoadPinned(listPath, PinStore.Default()).Current.PoleSid == sid;
            else listPath = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Réinitialisation] " + ex.Message); }
        Algosafe.Core.Fleet.FleetDirectory? fleet = null;
        try { fleet = Algosafe.Agent.FleetService.Load(_config); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Réinitialisation] " + ex.Message); }

        using var dlg = new ResetDialog(listPath, canList, fleet?.Path, fleet?.Current.Installer(sid) is not null, _config.Folders.Count);
        if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
        var now = DateTime.Now;
        var done = new List<string>();
        try
        {
            if (dlg.SetAsideList && Algosafe.Core.Services.OrganisationReset.SetAside(listPath!, now) is { } l)
                done.Add(T($"Liste des services mise de côté : {l}", $"Department list set aside: {l}"));
            if (dlg.SetAsideFleet && Algosafe.Core.Services.OrganisationReset.SetAside(fleet!.Path, now) is { } f)
                done.Add(T($"Réglages du parc mis de côté : {f}", $"Fleet settings set aside: {f}"));
            _config.Services = null;
            _config.LastServices = null;
            _config.Fleet = null;
            _config.LastFleet = null;
            foreach (var link in _config.Folders) link.Services = null;
            SaveConfig();
            Algosafe.Core.Fleet.FleetCache.Write(Algosafe.Core.Fleet.FleetSettings.None);
            if (Algosafe.Core.Services.OrganisationReset.ArchivePins(PinStore.Default(), now) is { } archive)
                done.Add(T($"Mémoire de ce poste rangée dans {archive}", $"This PC's memory stored in {archive}"));
            if (dlg.EraseKey)
            {
                if (PcIdentity.HasOffDomainIdentity)
                {
                    File.Delete(PcIdentity.DefaultFile);
                    PcIdentity.Forget();
                }
                bool erased = store?.DeleteOwn(sid) == true;
                new OwnIdentityGuard(PinStore.Default()).Forget(sid);
                done.Add(erased ? T("Votre clé de signature est effacée : une nouvelle sera créée.", "Your signing key is erased: a new one will be created.")
                                : T("Copies de votre clé effacées sur ce poste (aucune fiche trouvée dans l'annuaire).", "Copies of your key erased on this PC (no record found in the directory)."));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _log("[Réinitialisation] " + ex);
            MessageBox.Show(owner, T("Réinitialisation interrompue : ", "Reset interrupted: ") + ex.Message + (done.Count > 0 ? "\n\n" + T("Déjà fait :\n", "Already done:\n") + string.Join("\n", done) : ""),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        _log("[Réinitialisation] " + (done.Count == 0 ? "réglages oubliés sur ce poste" : string.Join(" ; ", done)));
        MessageBox.Show(owner, T("Réglages réinitialisés. L'agent va redémarrer.\n\n", "Settings reset. The agent will restart.\n\n") + string.Join("\n", done.Select(x => "• " + x)),
            "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        _restartAfterReset = true;
        return true;
    }

    /// <summary>« Récupérer des fichiers… » : clé de récupération ou code personnel, pour un dossier dont on n'est pas membre.</summary>
    internal void RecoverFiles(IWin32Window? owner = null)
    {
        string? share;
        lock (_agents) share = _agents.FirstOrDefault()?.Link.SharePath;
        RecoveryFiles.Run(owner, _config, share is null ? null : ShareLayout.Parent(share));
    }

    private void SaveConfig()
    {
        try { _config.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Réglages non enregistrés : " + ex.Message); }
        PublishSoon();
    }

    // ---------- Réglages qui suivent la personne (0.32.0) ----------

    private System.Threading.Timer? _roamingTimer;
    private bool _recovering;

    /// <summary>Publie, quelques secondes après le dernier changement, les dossiers et préférences de ce poste dans l'annuaire.</summary>
    private void PublishSoon()
    {
        if (_disposed) return;
        var timer = _roamingTimer ??= new System.Threading.Timer(_ =>
        {
            try { RoamingSettings.Publish(_config, _log); }
            catch (Exception ex) { _log("Réglages personnels non enregistrés : " + ex.Message); } // liste modifiée pendant la lecture… : au prochain passage
        });
        try { timer.Change(TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Dossiers de vos autres postes pas encore reliés ici : proposés une fois (fenêtre sur un nouveau poste, bulle sinon).
    /// </summary>
    private void CheckRoaming(bool dialog)
    {
        Task.Run(() =>
        {
            List<Core.Settings.PcSettings> pcs;
            try { pcs = RoamingSettings.ReadAll(_config, _log); }
            catch (Exception ex) { _log("Réglages personnels : " + ex.Message); return; }
            var missing = RoamingSettings.Missing(_config, pcs);
            if (missing.Count == 0) return;
            var key = RoamingSettings.OfferKey(missing);
            if (key == _config.RoamingOffered) return;
            _ui.Post(_ =>
            {
                if (_disposed || _recovering) return;
                _config.RoamingOffered = key;
                SaveConfig();
                if (dialog) RecoverFolders(pcs);
                else _icon.ShowBalloonTip(15000, T("Dossiers de vos autres postes", "Folders from your other PCs"),
                    T($"{missing.Count} dossier(s) relié(s) sur vos autres postes ne le sont pas sur celui-ci : menu de l'icône, « Retrouver mes dossiers et réglages… ».",
                      $"{missing.Count} folder(s) linked on your other PCs are not linked on this one: icon menu, \"Recover my folders and settings…\"."), ToolTipIcon.Info);
            }, null);
        });
    }

    /// <summary>« Retrouver mes dossiers et réglages… » : relie les dossiers choisis et reprend les préférences.</summary>
    internal void RecoverFolders() => RecoverFolders(null);

    private void RecoverFolders(List<Core.Settings.PcSettings>? pcs)
    {
        if (_recovering) return;
        _recovering = true;
        try
        {
            pcs ??= RoamingSettings.ReadAll(_config, _log);
            using var dlg = new RoamingDialog(_config, pcs);
            if (dlg.ShowDialog() != DialogResult.OK) return;
            bool restart = dlg.Preferences is { } prefs && RoamingSettings.ApplyPreferences(_config, prefs.Preferences, _log);
            foreach (var link in dlg.Links) AddLink(link, open: false);
            SaveConfig();
            if (dlg.Preferences is not null) { RefreshFolderIcons(); RefreshShareRedirect(); }
            _log($"Retrouvés depuis les autres postes : {dlg.Links.Count} dossier(s){(dlg.Preferences is null ? "" : ", préférences")}{(dlg.Failed.Count > 0 ? $", {dlg.Failed.Count} échec(s)" : "")}.");
            var text = T($"{dlg.Links.Count} dossier(s) relié(s) sur ce poste.", $"{dlg.Links.Count} folder(s) linked on this PC.")
                + (dlg.Preferences is null ? "" : T(" Préférences reprises.", " Preferences applied."))
                + (dlg.Failed.Count == 0 ? "" : T("\n\nNon reliés :\n", "\n\nNot linked:\n") + string.Join("\n", dlg.Failed))
                + (restart ? T("\n\nAlgosafe redémarre pour changer de langue.", "\n\nAlgosafe restarts to change language.") : "");
            MessageBox.Show(text, "Algosafe", MessageBoxButtons.OK, dlg.Failed.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            if (restart)
            {
                UpdateService.Restart();
                Dispose();
                Application.Exit();
                return;
            }
            Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            _log("Retrouver mes dossiers : " + ex);
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _recovering = false; }
    }

    private SearchForm? _search;

    /// <summary>Recherche par nom dans les dossiers du poste (une seule fenêtre à la fois).</summary>
    private void ShowSearch()
    {
        if (_search is { IsDisposed: false }) { _search.Activate(); return; }
        List<FolderAgent> Agents() { lock (_agents) return _agents.ToList(); }
        _search = new SearchForm(
            () => Agents().Select(a => (Folder: a.Name, Root: a.LocalPath)).ToList(),
            q => Agents().SelectMany(a => a.SearchContent(q).Select(h =>
            {
                var rel = h.Name.Replace('/', Path.DirectorySeparatorChar);
                return new NameSearch.Hit(a.Name, Path.Combine(a.LocalPath, rel), rel, false, InContent: true);
            })).ToList(),
            () =>
            {
                var agents = Agents();
                int pending = agents.Where(a => !a.Paranoid).Sum(a => a.IndexPending);
                var parts = new List<string>();
                if (pending > 0) parts.Add(T($"Index du contenu en préparation : {pending} fichier(s) pas encore lu(s).", $"Content index being built: {pending} file(s) not read yet."));
                if (agents.Any(a => a.Paranoid)) parts.Add(T("Dossiers en mode parano : noms seulement.", "Paranoid folders: names only."));
                return string.Join("  ", parts);
            });
        _search.Show();
    }

    private void Refresh()
    {
        var menu = new ContextMenuStrip();
        Theme.Apply(menu);
        menu.Items.Add(new ToolStripMenuItem($"Algosafe {Program.ShortVersion}") { Enabled = false });
        menu.Items.Add(new ToolStripMenuItem(T("Ouvrir le tableau de bord", "Open the dashboard"), null, (_, _) => ShowDashboard()) { Font = Theme.Bold });
        menu.Items.Add(new ToolStripMenuItem(T("Rechercher dans Algosafe…", "Search in Algosafe…"), null, (_, _) => ShowSearch()));
        menu.Items.Add(new ToolStripSeparator());
        foreach (var a in _agents)
        {
            var folder = new ToolStripMenuItem($"{a.Name} — {a.LastStatus}");
            folder.DropDownItems.Add(T("Ouvrir dans l'Explorateur", "Open in File Explorer"), null, (_, _) => Process.Start(new ProcessStartInfo(a.ExplorerPath) { UseShellExecute = true }));
            var offline = new ToolStripMenuItem(T($"Disponible hors ligne ({a.Link.OfflineLabel})", $"Available offline ({a.Link.OfflineLabel})") + (_fleet.OfflineAllowed == false ? Imposed : ""))
                { Checked = a.KeepOffline, CheckOnClick = true, Enabled = _fleet.OfflineAllowed != false };
            offline.Click += (_, _) => SetKeepOffline(a, offline.Checked);
            var duration = new ToolStripMenuItem(T("Durée sans contact avec le partage", "Time without contact with the share"));
            foreach (var (label, days) in new (string, int?)[] { (T("7 jours (par défaut)", "7 days (default)"), null), (T("14 jours", "14 days"), 14), (T("30 jours", "30 days"), 30), (T("Sans limite…", "No limit…"), 0) })
            {
                var item = new ToolStripMenuItem(label) { Checked = a.Link.OfflineDays == days || (days is null && a.Link.OfflineDays == 7) };
                if (_fleet.MaxOfflineDays is { } max && (days == 0 || (days ?? 7) > max)) { item.Enabled = false; item.Text += Imposed; }
                item.Click += (_, _) => SetOfflineDays(a, days);
                duration.DropDownItems.Add(item);
            }
            folder.DropDownItems.Add(duration);
            folder.DropDownItems.Add(offline);
            var paranoid = new ToolStripMenuItem(T("Mode parano (aucune copie en clair sur ce poste)", "Paranoid mode (no plaintext copy on this PC)") + ParanoidSuffix(a))
                { Checked = a.Paranoid, CheckOnClick = true, Enabled = _fleet.Paranoid is null && !a.ParanoidForced };
            paranoid.Click += (_, _) => SetParanoid(a, paranoid.Checked);
            folder.DropDownItems.Add(paranoid);
            folder.DropDownItems.Add(a.IsAdmin ? T("Partager…", "Share…") : T("Membres du dossier…", "Folder members…"), null, (_, _) => ShowShare(a));
            if (a.Conflicts.Count > 0)
                folder.DropDownItems.Add(T($"Conflits à résoudre ({a.Conflicts.Count})…", $"Conflicts to resolve ({a.Conflicts.Count})…"), null, (_, _) => { using var f = new ConflictForm(a); f.ShowDialog(); });
            var elsewhere = a.OpenElsewhere();
            if (elsewhere.Count > 0)
                folder.DropDownItems.Add(T($"Ouverts sur d'autres postes ({elsewhere.Count})…", $"Open on other PCs ({elsewhere.Count})…"), null, (_, _) => MessageBox.Show(
                    string.Join("\n", elsewhere.Select(x => T($"{x.Name} : {x.Who}, depuis {x.Since.ToLocalTime():HH:mm}", $"{x.Name}: {x.Who}, since {x.Since.ToLocalTime():HH:mm}"))),
                    $"Algosafe — {a.Name}", MessageBoxButtons.OK, MessageBoxIcon.Information));
            folder.DropDownItems.Add(T("Corbeille du dossier…", "Folder recycle bin…"), null, (_, _) => { using var f = new TrashForm(a); f.ShowDialog(); });
            folder.DropDownItems.Add(T("Versions précédentes d'un fichier…", "Previous versions of a file…"), null, (_, _) => ShowVersions(a));
            if (a.JournalRepairNeeded)
            {
                if (a.CanRepairJournal)
                    folder.DropDownItems.Add(T("Réparer le journal de clés…", "Repair the key journal…"), null, (_, _) => RepairJournal(a));
                else
                    folder.DropDownItems.Add(new ToolStripMenuItem(T("Journal de clés à réparer par un administrateur", "Key journal to be repaired by an administrator")) { Enabled = false });
            }
            if (a.HeldDeletions > 0)
                folder.DropDownItems.Add(T($"Suppressions suspectes ({a.HeldDeletions})…", $"Suspicious deletions ({a.HeldDeletions})…"), null, (_, _) => ConfirmHeld(a));
            if (a.PendingRecovery is not null && a.IsAdmin)
                folder.DropDownItems.Add(T("Clés de récupération à confirmer…", "Recovery keys to confirm…"), null, (_, _) => ConfirmRecovery(a));
            if (a.ReplayedFiles > 0)
                folder.DropDownItems.Add(T($"Versions plus anciennes refusées ({a.ReplayedFiles})…", $"Older versions refused ({a.ReplayedFiles})…"), null, (_, _) => ConfirmOlder(a));
            if (a.PlainFiles.Count > 0)
                folder.DropDownItems.Add(T($"Fichiers en clair sur le partage ({a.PlainFiles.Count})…", $"Unencrypted files on the share ({a.PlainFiles.Count})…"), null, (_, _) => ShowPlainFiles(a));
            if (a.CanMove)
            {
                folder.DropDownItems.Add(T("Renommer le dossier…", "Rename the folder…"), null, (_, _) => RenameFolder(a));
                folder.DropDownItems.Add(T("Déplacer le dossier…", "Move the folder…"), null, (_, _) => MoveFolder(a));
                if (a.PlaceRefused)
                    folder.DropDownItems.Add(T("Confirmer son emplacement actuel…", "Confirm its current location…"), null, (_, _) => ConfirmPlace(a));
            }
            if (a.IsOwner)
                folder.DropDownItems.Add(T("Qui peut renommer ou déplacer…", "Who can rename or move…"), null, (_, _) => ChooseMovers(a));
            folder.DropDownItems.Add(T("Changer l'emplacement réseau…", "Change network location…"), null, (_, _) => ChangeShareLocation(a));
            folder.DropDownItems.Add(T("Retirer de cet ordinateur…", "Remove from this computer…"), null, (_, _) => RemoveLink(a));
            if (a.IsAdmin || a.Decryption is { Finished: false })
                folder.DropDownItems.Add(a.Decryption is { Finished: false } ? T("Reprendre le retrait du chiffrement…", "Resume removing the encryption…")
                    : T("Retirer le chiffrement…", "Remove encryption…"), null, (_, _) => RemoveEncryption(a));
            if (a.IsAdmin)
                folder.DropDownItems.Add(T($"Avis de récupération ({a.Notices.Count})…", $"Recovery notices ({a.Notices.Count})…"), null, (_, _) => ShowNotices(a, a.Notices, isNew: false));
            if (a.IsAdmin)
                folder.DropDownItems.Add(T("Activité du dossier…", "Folder activity…"), null, (_, _) => { using var f = new ActivityForm(a); f.ShowDialog(); });
            folder.DropDownItems.Add(T("Vérifier l'intégrité du dossier", "Check folder integrity"), null, (_, _) => VerifyFolder(a));
            folder.DoubleClick += (_, _) => Process.Start(new ProcessStartInfo(a.ExplorerPath) { UseShellExecute = true });
            menu.Items.Add(folder);
        }
        if (_agents.Count == 0) menu.Items.Add(new ToolStripMenuItem(T("Aucun dossier", "No folder")) { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(T("Ajouter un dossier existant…", "Add an existing folder…"), null, (_, _) => AddExisting());
        menu.Items.Add(T("Créer un dossier sécurisé…", "Create a secure folder…"), null, (_, _) => CreateNew());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(T("Mon empreinte…", "My fingerprint…"), null, (_, _) => ShowMyFingerprint());
        menu.Items.Add(T("Mes clés…", "My keys…"), null, (_, _) => ShowKeys());
        if (PcIdentity.OffDomainAllowed)
            menu.Items.Add(T("Ouvrir une invitation…", "Open an invitation…"), null, (_, _) => { using var dlg = new OpenInvitationDialog(); dlg.ShowDialog(); });
        if (PcIdentity.HasOffDomainIdentity)
            menu.Items.Add(T("Protection de mon identité…", "Protect my identity…"), null, (_, _) =>
            {
                using var dlg = new ProtectionDialog();
                if (dlg.ShowDialog() == DialogResult.OK && dlg.Applied is not null)
                    MessageBox.Show(T("Protection changée. Elle servira au prochain démarrage de l'agent.", "Protection changed. It will be used the next time the agent starts."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        menu.Items.Add(T("Services et responsables…", "Departments and managers…"), null, (_, _) => ShowServices());
        if (_fleetRole == FleetRole.Installer) menu.Items.Add(T("Gérer le parc…", "Manage the fleet…"), null, (_, _) => ManageFleet());
        else if (_fleetRole == FleetRole.CanCreate) menu.Items.Add(T("Devenir installateur du parc…", "Become the fleet installer…"), null, (_, _) => CreateFleet());
        menu.Items.Add(T("Réglages…", "Settings…"), null, (_, _) => ShowSettings());
        menu.Items.Add(T("Retrouver mes dossiers et réglages…", "Recover my folders and settings…"), null, (_, _) => RecoverFolders());
        menu.Items.Add(T("Synchroniser maintenant", "Sync now"), null, (_, _) => Task.Run(() => _agents.ForEach(a => a.SyncNow())));
        var last = BackupService.LastSuccess;
        menu.Items.Add(_config.Backup is null ? T("Sauvegarder maintenant (aucun disque réglé)", "Back up now (no disk set)")
            : T($"Sauvegarder maintenant sur {_config.Backup}", $"Back up now to {_config.Backup}") + (last is null ? "" : T($" (dernière : {last.Value.ToLocalTime():dd/MM HH:mm})", $" (last: {last.Value.ToLocalTime():dd/MM HH:mm})")),
            null, (_, _) => BackupNow());
        if (_backup.Blocked)
            menu.Items.Add(T("Sauvegarder quand même (garde-fou rançongiciel)", "Back up anyway (ransomware safeguard)"), null, (_, _) =>
            {
                if (MessageBox.Show(T("Plus de 20 % des fichiers ont changé depuis la dernière sauvegarde. Si les fichiers s'ouvrent normalement, continuer ?", "More than 20% of the files changed since the last backup. If the files open normally, continue?"),
                        "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    BackupNow(force: true);
            });
        menu.Items.Add(T("Rechercher une mise à jour", "Check for updates"), null, (_, _) => CheckForUpdates());
        menu.Items.Add(T("Ouvrir le journal", "Open the log"), null, (_, _) => Program.OpenLog());
        menu.Items.Add(T("Créer un rapport de diagnostic", "Create a diagnostic report"), null, (_, _) => CreateReport());
        menu.Items.Add(T("Désinstaller Algosafe…", "Uninstall Algosafe…"), null, (_, _) =>
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "desinstaller --fenetre") { UseShellExecute = false }));
        menu.Items.Add(T("Quitter", "Quit"), null, (_, _) => { Dispose(); Application.Exit(); });
        var old = _icon.ContextMenuStrip;
        _icon.ContextMenuStrip = menu;
        old?.Dispose();
        // Icône d'alerte dès qu'un dossier a un problème (partage injoignable, fichier refusé…).
        _icon.Icon = _agents.Any(a => a.HasProblem) ? AppIcons.TrayWarning : AppIcons.TrayMain;
        var status = _agents.Count == 0 ? T("aucun dossier", "no folder") : string.Join(", ", _agents.Select(a => $"{a.Name} : {a.LastStatus}"));
        var tip = $"Algosafe {Program.ShortVersion} — {status}";
        _icon.Text = tip[..Math.Min(127, tip.Length)];
        RefreshDashboard();
    }

    /// <summary>
    /// « Rechercher une mise à jour » : regarde le partage puis la page GitHub, et dit toujours ce qu'il en est (à jour,
    /// version trouvée, cause d'un échec). Une version annoncée a sa propre fenêtre ; une version installée redémarre l'agent.
    /// </summary>
    internal void CheckForUpdates()
    {
        if (ShowInstallInProgress()) return;
        _icon.ShowBalloonTip(4000, "Algosafe", T("Recherche d'une mise à jour…", "Checking for updates…"), ToolTipIcon.Info);
        Task.Run(async () =>
        {
            var lines = new List<string>();
            try
            {
                lines.Add(_updates.CheckNow());
                if (await _releases.CheckAsync(manual: true) is not { } github) return; // version annoncée : fenêtre d'annonce
                lines.Add(github);
            }
            catch (Exception ex)
            {
                _log("[Mises à jour] Recherche impossible : " + ex);
                lines.Add(T("Recherche impossible : ", "Check failed: ") + ex.Message);
            }
            var text = T($"Version installée : {UpdateService.Installed}.", $"Installed version: {UpdateService.Installed}.") + "\n\n" + string.Join("\n\n", lines);
            _ui.Post(_ => MessageBox.Show(text, T("Algosafe — mises à jour", "Algosafe — updates"), MessageBoxButtons.OK, MessageBoxIcon.Information), null);
        });
    }

    /// <summary>
    /// Clé d'installateur pour valider une version (0.36.3) : celle que les réglages du parc ont enregistrée pour cette
    /// personne, cherchée dans l'annuaire des réglages du parc puis dans ceux de chaque dossier ouvert. Avant, seul l'annuaire
    /// du premier dossier OUVERT était lu : si le premier dossier relié ne s'ouvrait pas (partage injoignable…), ou si
    /// l'annuaire d'un autre partage portait une autre clé, la validation était refusée (« signataire inconnu »).
    /// </summary>
    private (Algosafe.Core.Signing.SigningKey Key, string Sid) OpenInstallerKey() =>
        OpenInstallerKey(Algosafe.Agent.FleetService.Load(_config)?.Current
            ?? throw new InvalidOperationException(T("Réglages du parc introuvables : impossible de signer la validation.", "Fleet settings not found: cannot sign the approval.")));

    /// <summary>
    /// Même recherche pour chaque modification des réglages du parc (0.36.5) : « Gérer le parc » ne lisait que l'annuaire du
    /// premier dossier relié, et refusait tout (« Votre clé de signature n'est pas celle notée pour vous… ») quand la clé
    /// d'installateur était dans un autre annuaire.
    /// </summary>
    internal (Algosafe.Core.Signing.SigningKey Key, string Sid) OpenInstallerKey(Algosafe.Core.Fleet.FleetRecord fleet)
    {
        var stores = new List<IdentityStore>();
        if (Algosafe.Agent.FleetService.Identities(_config) is { } main) stores.Add(main);
        if ((_config.Directory ?? _config.LastDirectory) is { Length: > 0 } dir) stores.Add(new IdentityStore(dir));
        if (_config.LastDirectory is { Length: > 0 } last) stores.Add(new IdentityStore(last));
        lock (_agents) stores.AddRange(_agents.Select(a => a.Identities));
        foreach (var f in _config.Folders)
        {
            try { stores.Add(ShareLayout.Identities(_config, f.SharePath)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        // Annuaire d'à côté des réglages du parc et de leurs dossiers parents : celui où la clé d'installateur a été créée,
        // même si plus aucun dossier relié ne s'en sert (dossiers retirés puis nouvel annuaire ailleurs).
        try
        {
            for (var d = Algosafe.Agent.FleetService.PathFor(_config) is { } fp ? Path.GetDirectoryName(Path.GetFullPath(fp)) : null; d is not null; d = Path.GetDirectoryName(d))
            {
                var candidate = Path.Combine(d, Algosafe.Core.Files.TechnicalFolders.Directory);
                if (Directory.Exists(candidate)) stores.Add(new IdentityStore(candidate));
                if (Path.GetPathRoot(d) == d) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        var tried = new List<string>();
        string? sid = null;
        foreach (var store in stores.DistinctBy(x => Path.GetFullPath(x.Directory), StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var protector = PcIdentity.For(store);
                sid = protector.CurrentUserSid;
                var wanted = fleet.Installer(sid)?.SigningKey;
                if (wanted is null) continue;
                // Fiche actuelle d'une autre clé (ou absente) : copie de fiche gardée par ce poste (ancienne clé, annuaire recréé…).
                if (!(store.Find(sid)?.PublicKey is { } current && current.AsSpan().SequenceEqual(wanted))
                    && store.OpenSavedCopy(protector, wanted) is { } saved)
                {
                    _log($"[Parc] Clé d'installateur prise dans la copie de fiche gardée par ce poste ({FolderAccess.Fingerprint(wanted)}).");
                    return (saved, sid);
                }
                var key = store.OpenOwn(protector);
                if (key.PublicKey.AsSpan().SequenceEqual(wanted)) return (key, sid);
                tried.Add($"{store.Directory} : {FolderAccess.Fingerprint(key.PublicKey)}");
                key.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                           or System.Security.Cryptography.CryptographicException)
            {
                tried.Add($"{store.Directory} : {ex.Message}");
            }
        }
        var expected = sid is not null && fleet.Installer(sid) is { } me ? FolderAccess.Fingerprint(me.SigningKey) : null;
        _log("[Parc] Clé d'installateur introuvable. Attendue : " + (expected ?? "(compte absent des installateurs)") + ". Essayées : " + string.Join(" ; ", tried));
        throw new InvalidOperationException(expected is null
            ? T("Ce compte n'est pas installateur des réglages du parc épinglés : impossible de signer.", "This account is not an installer of the pinned fleet settings: cannot sign.")
            : T($"Votre clé de signature actuelle n'est pas celle enregistrée comme installateur dans les réglages du parc (empreinte attendue : {expected}). " +
                "Votre clé a sans doute été recréée (réinitialisation, autre poste ou autre annuaire). Un autre installateur peut vous retirer puis vous rajouter avec votre nouvelle empreinte ; " +
                "si vous êtes le seul, rattachez le poste à l'annuaire qui porte cette clé ou créez de nouveaux réglages du parc. Détail dans le journal.",
                $"Your current signing key is not the one registered as installer in the fleet settings (expected fingerprint: {expected}). " +
                "Your key was probably recreated (reset, other PC or other directory). Another installer can remove you and add you back with your new fingerprint; " +
                "if you are the only one, link this PC to the directory holding that key or create new fleet settings. Details in the log."));
    }

    /// <summary>Mise à jour installée : l'agent prévient, puis redémarre sur la nouvelle version.</summary>
    /// <summary>
    /// Nouvelle version sur la page GitHub : l'installateur la valide (déployée à tous les agents du partage, signée de sa
    /// clé), la remet à plus tard ou l'ignore. Sans réglages du parc, la validation installe sur ce poste seulement.
    /// </summary>
    private void AnnounceRelease(Algosafe.Core.Updates.PublishedRelease release, Algosafe.Core.Updates.UpdateManifest manifest, ReleaseWatcher.Role role)
    {
        if (ShowInstallInProgress()) return; // une installation est déjà en cours : on ne la relance pas
        var notes = release.Notes.Length > 1200 ? release.Notes[..1200] + "…" : release.Notes;
        // Sans clés de l'éditeur épinglées, rien ne prouve que la version vient de l'éditeur : on le dit.
        // Sa signature n'est vérifiée (ReleaseRelay.CheckAsync) que si ses clés de sécurité sont épinglées dans l'agent.
        var editor = UpdateService.Editor;
        bool signedByPublisher = editor is not null;
        notes += signedByPublisher
            ? T("\n\nSignée par l'éditeur avec sa clé de sécurité.", "\n\nSigned by the publisher with their security key.")
            : T("\n\nManifeste non signé par l'éditeur : vérifiez sur la page GitHub que cette version est attendue.", "\n\nManifest not signed by the publisher: check on the GitHub page that this version is expected.");
        var target = role == ReleaseWatcher.Role.Installer
            ? T("Oui : la valider et la déployer à tous les agents du parc (signée de votre clé d'installateur).", "Yes: approve it and deploy it to every agent in the fleet (signed with your installer key).")
            : T("Oui : l'installer sur ce PC.", "Yes: install it on this PC.");
        var answer = MessageBox.Show(
            T($"Algosafe {manifest.Version} est disponible (vous avez {UpdateService.Installed}).\n\n{notes}\n\n{target}\nNon : plus tard.\nAnnuler : ignorer cette version.", $"Algosafe {manifest.Version} is available (you have {UpdateService.Installed}).\n\n{notes}\n\n{target}\nNo: later.\nCancel: skip this version."),
            T("Algosafe — nouvelle version", "Algosafe — new version"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Cancel) { ReleaseWatcher.Ignore(manifest.Version); return; }
        if (answer != DialogResult.Yes) return;
        var progress = new UpdateProgressForm(manifest.Version);
        _installing = progress;
        progress.Step(T("Téléchargement depuis la page GitHub…", "Downloading from the GitHub page…"));
        progress.Show();
        void Ui(Action<UpdateProgressForm> act) => _ui.Post(_ => { if (!progress.IsDisposed) act(progress); }, null);
        Task.Run(async () =>
        {
            try
            {
                long shown = -1;
                var staged = await Algosafe.Core.Updates.ReleaseRelay.DownloadAsync(release, manifest, UpdateService.LocalStaging,
                    _releases.Download, (done, total) =>
                    {
                        // Au plus une mise à jour de la fenêtre par Mo reçu.
                        if (done != total && done - Interlocked.Read(ref shown) < 1048576) return;
                        Interlocked.Exchange(ref shown, done);
                        Ui(f => f.Bytes(done, total));
                    });
                if (role == ReleaseWatcher.Role.Self)
                {
                    Ui(f => f.Step(T("Installation sur ce poste…", "Installing on this PC…"), marquee: true));
                    _updates.InstallStaged(staged, manifest);
                    Ui(f => f.Done(T($"Version {manifest.Version} installée : Algosafe redémarre.", $"Version {manifest.Version} installed: Algosafe restarts."), ok: true));
                    return;
                }
                Ui(f => f.Step(T("Validation et dépôt sur le partage…", "Approving and putting it on the share…"), marquee: true));
                var (installerKey, signer) = OpenInstallerKey();
                using var key = installerKey;
                var endorsed = Algosafe.Core.Updates.ReleaseRelay.Endorse(manifest, key, People.Name(signer));
                var trusted = _updates.Trusted();
                // Le manifeste de la CI et la signature de l'éditeur sont déposés à côté : les agents vérifient les deux signatures.
                var proof = editor is null ? null : await Algosafe.Core.Updates.ReleaseRelay.DownloadEditorProof(release, _releases.Download);
                var pruned = Algosafe.Core.Updates.ReleaseRelay.Deploy(staged, endorsed, trusted, _updates.UpdatesDir, editor, proof);
                _log($"[Versions GitHub] Version {manifest.Version} validée et déployée dans {_updates.UpdatesDir}.");
                if (pruned.Count > 0) _log($"[Versions GitHub] Anciennes versions effacées du partage : {string.Join(", ", pruned)}.");
                // Ce poste aussi : s'il n'installe pas la version (refus, erreur), l'installateur doit le savoir.
                Ui(f => f.Step(T("Installation sur ce poste…", "Installing on this PC…"), marquee: true));
                var here = _updates.CheckNow();
                _log("[Versions GitHub] Ce poste : " + here);
                var deployed = T($"Version {manifest.Version} déployée : les agents du partage l'installeront dans l'heure.", $"Version {manifest.Version} deployed: the agents on the share will install it within the hour.");
                Ui(f => f.Done(UpdateService.Installed >= manifest.ParsedVersion
                    ? deployed + T(" Ce poste l'a installée : Algosafe redémarre.", " This PC installed it: Algosafe restarts.")
                    : deployed + T(" Ce poste ne l'a pas encore installée : ", " This PC has not installed it yet: ") + here, ok: UpdateService.Installed >= manifest.ParsedVersion));
            }
            catch (Exception ex)
            {
                // Toute erreur est montrée : une exception non prévue laissait la fenêtre se fermer sans rien installer ni rien dire.
                _log("[Versions GitHub] Installation impossible : " + ex);
                Ui(f => f.Done(T("La version n'a pas pu être installée : ", "The version could not be installed: ") + ex.Message, ok: false));
            }
            finally
            {
                _ui.Post(_ => { if (ReferenceEquals(_installing, progress)) _installing = null; }, null);
            }
        });
    }

    /// <summary>Fenêtre de la sauvegarde demandée (une seule à la fois), remontrée si on redemande.</summary>
    private WorkProgressForm? _backupWindow;

    /// <summary>
    /// « Sauvegarder maintenant » : fenêtre d'avancement (dossier en cours, octets, temps restant), qu'on peut masquer ;
    /// le résultat arrive ensuite en bulle comme pour la sauvegarde automatique.
    /// </summary>
    internal void BackupNow(bool force = false)
    {
        if (_backupWindow is { IsDisposed: false } open) { open.Show(); open.Activate(); return; }
        if (_backup.Running)
        {
            _icon.ShowBalloonTip(4000, T("Sauvegarde Algosafe", "Algosafe backup"), T("Une sauvegarde est déjà en cours.", "A backup is already running."), ToolTipIcon.Info);
            return;
        }
        if (!_backup.DiskReady) { Task.Run(() => _backup.RunNow(force: force)); return; } // explique pourquoi (aucun disque, disque débranché)
        _backupWindow = WorkProgressForm.Start(T("Sauvegarde Algosafe", "Algosafe backup"),
            T($"Copie de vos dossiers chiffrés sur {_config.Backup}. Vous pouvez masquer cette fenêtre : la sauvegarde continue.",
              $"Copying your encrypted folders to {_config.Backup}. You can hide this window: the backup goes on."),
            f => _backup.RunNow(force: force, progress: f.Display, step: f.Display.Step),
            error =>
            {
                _backupWindow = null;
                if (error is not null) _log("[Sauvegarde] " + error);
            });
    }

    /// <summary>Installation d'une version GitHub en cours (une seule à la fois) : sa fenêtre d'avancement.</summary>
    private UpdateProgressForm? _installing;

    /// <summary>Vrai (et la fenêtre d'avancement est remontrée) si une installation est déjà en cours.</summary>
    private bool ShowInstallInProgress()
    {
        if (_installing is not { IsDisposed: false } f) return false;
        f.Show();
        f.Activate();
        return true;
    }

    private void Updated(Algosafe.Core.Updates.UpdateManifest m)
    {
        _icon.ShowBalloonTip(10000, T("Algosafe mis à jour", "Algosafe updated"), T($"Version {m.Version} installée. {m.Notes}", $"Version {m.Version} installed. {m.Notes}").Trim(), ToolTipIcon.Info);
        _log($"Redémarrage sur la version {m.Version}.");
        UpdateService.Restart();
        Dispose();
        Application.Exit();
    }

    /// <summary>Fichiers déposés en clair sur le partage : liste, et chiffrement immédiat pour les rédacteurs.</summary>
    private void ShowPlainFiles(FolderAgent a)
    {
        var list = string.Join("\n", a.PlainFiles.Take(15).Select(p => $"• {p.LogicalPath} ({p.Length:N0} o)")) + (a.PlainFiles.Count > 15 ? T($"\n… et {a.PlainFiles.Count - 15} autre(s)", $"\n… and {a.PlainFiles.Count - 15} more") : "");
        var text = T($"Ces fichiers ont été déposés directement sur le partage de « {a.Name} », sans chiffrement : quiconque a les droits du serveur peut les lire.\n\n{list}", $"These files were put directly on the share of \"{a.Name}\", unencrypted: anyone with rights on the server can read them.\n\n{list}");
        if (!a.CanWrite) { MessageBox.Show(text + T("\n\nVous êtes lecteur : prévenez un rédacteur ou un administrateur du dossier.", "\n\nYou are a reader: tell an editor or an administrator of the folder."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (MessageBox.Show(text + T("\n\nLes chiffrer maintenant et retirer les copies en clair du partage ?", "\n\nEncrypt them now and remove the plaintext copies from the share?"), "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        WorkProgressForm.Start(T($"Chiffrement des fichiers en clair de « {a.Name} »", $"Encrypting the plaintext files of \"{a.Name}\""), null, f =>
        {
            try { var n = a.EncryptPlainFiles(f.Display); _ui.Post(_ => _icon.ShowBalloonTip(8000, "Algosafe", T($"{n} fichier(s) chiffré(s) et retiré(s) du partage.", $"{n} file(s) encrypted and removed from the share."), ToolTipIcon.Info), null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _log($"[{a.Name}] Chiffrement des fichiers en clair : {ex}");
                _ui.Post(_ => MessageBox.Show(T("Chiffrement impossible : ", "Encryption failed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning), null);
            }
        }, _ => { });
    }

    private void CreateReport()
    {
        try
        {
            var zip = DiagnosticReport.Create(_config, Program.LogFile);
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{zip}\"");
            _icon.ShowBalloonTip(8000, "Algosafe", T("Rapport créé sur le Bureau. Noms de fichiers, chemins et comptes y sont masqués : vous pouvez l'envoyer.", "Report created on the Desktop. File names, paths and accounts are masked: you can send it."), ToolTipIcon.Info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(T("Rapport impossible : ", "Report failed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Choix d'un fichier du dossier local, puis ses versions précédentes.</summary>
    private void ShowVersions(FolderAgent a)
    {
        using var pick = new OpenFileDialog
        {
            Title = T($"Fichier de « {a.Name} » dont voir les versions", $"File of \"{a.Name}\" whose versions to show"),
            InitialDirectory = a.LocalPath, RestoreDirectory = true, CheckFileExists = true, DereferenceLinks = false,
        };
        if (pick.ShowDialog() != DialogResult.OK) return;
        var id = a.FileIdOf(pick.FileName);
        if (id is null)
        {
            MessageBox.Show(T($"Ce fichier n'appartient pas à « {a.Name} », ou n'est pas encore envoyé sur le partage.", $"This file does not belong to \"{a.Name}\", or has not been sent to the share yet."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var f = new VersionsForm(a, id.Value, Path.GetFileName(pick.FileName));
        f.ShowDialog();
    }

    /// <summary>Garde-fou : des éléments ont disparu du partage sans passer par la corbeille d'Algosafe.</summary>
    /// <summary>
    /// Journal du partage différent de celui vérifié par ce poste (partage restauré, puis modifié avant qu'un poste à jour
    /// ne le complète). L'administrateur choisit : remettre le journal de ce poste (recommandé : un retrait perdu dans la
    /// restauration reste valable) ou garder celui du partage.
    /// </summary>
    private void RepairJournal(FolderAgent a)
    {
        IReadOnlyList<FolderKeyRecord> divergent;
        try { divergent = a.DivergentJournalEntries(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        var lines = string.Join("\n", divergent.Select(e => T(
            $"  • entrée {e.Sequence}, {e.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}, par {People.Name(e.AuthorSid)}, membres : {string.Join(", ", e.Members.Select(m => $"{People.Name(m.Sid)} ({m.Role.ToDisplay()})"))}",
            $"  • entry {e.Sequence}, {e.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}, by {People.Name(e.AuthorSid)}, members: {string.Join(", ", e.Members.Select(m => $"{People.Name(m.Sid)} ({m.Role.ToDisplay()})"))}")));
        var text = T($"Le journal de clés de « {a.Name} » sur le partage n'est plus celui que ce poste a vérifié. Cela arrive quand le partage est restauré "
            + "depuis une sauvegarde puis modifié. Modifications du partage que ce poste ne connaît pas :\n\n" + lines + "\n\n"
            + "Oui : remettre le journal de ce poste (recommandé). Les modifications ci-dessus sont mises de côté et sont à refaire ; "
            + "un retrait perdu dans la restauration reste valable.\n"
            + "Non : garder le journal du partage sur ce poste. Les modifications que seul ce poste connaissait (un retrait, par exemple) sont perdues "
            + "et sont à refaire ; les autres postes à jour devront faire le même choix.",
            $"The key journal of \"{a.Name}\" on the share is no longer the one this PC verified. This happens when the share is restored "
            + "from a backup and then changed. Changes on the share that this PC does not know:\n\n" + lines + "\n\n"
            + "Yes: put back this PC's journal (recommended). The changes above are set aside and must be redone; "
            + "a removal lost in the restore stays in force.\n"
            + "No: keep the share's journal on this PC. Changes only this PC knew (a removal, for example) are lost "
            + "and must be redone; the other up-to-date PCs will have to make the same choice.");
        var choice = MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button3);
        if (choice == DialogResult.Cancel) return;
        Task.Run(() =>
        {
            try
            {
                if (choice == DialogResult.Yes) a.RestoreJournal(); else a.KeepShareJournal();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                _log($"[{a.Name}] Réparation du journal : {ex}");
                MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        });
    }

    private void ConfirmRecovery(FolderAgent a)
    {
        if (a.PendingRecovery is not { } pending) return;
        var text = T($"« {a.Name} » : {pending}\n\n"
            + "Les détenteurs des clés de récupération peuvent ouvrir tout le dossier. Ce changement vient de la liste des services "
            + "(nouveau responsable, nouvelle clé de dernier recours…). Vérifiez-le de vive voix auprès du responsable des services, "
            + "empreinte comprise.\n\nAppliquer ces clés de récupération à ce dossier ?",
            $"\"{a.Name}\": {pending}\n\n"
            + "Holders of recovery keys can open the whole folder. This change comes from the department list "
            + "(new manager, new last-resort key…). Check it in person with the head of departments, fingerprint included.\n\n"
            + "Apply these recovery keys to this folder?");
        if (MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Task.Run(() =>
        {
            try { a.ConfirmRecovery(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { _log($"[{a.Name}] Clés de récupération : {ex}"); }
        });
    }

    private void ConfirmOlder(FolderAgent a)
    {
        var text = T($"{a.ReplayedFiles} fichier(s) de « {a.Name} » ont été remplacés sur le partage par une version plus ancienne que celle déjà reçue par ce poste.\n\n"
            + "Causes possibles : serveur restauré depuis une sauvegarde, ou quelqu'un qui a remis une ancienne version hors d'Algosafe pour faire revenir un ancien contenu.\n"
            + "Tant que vous ne confirmez pas, ces versions sont refusées (un rédacteur qui a la dernière version sur son poste la renvoie automatiquement).\n\n"
            + "Accepter ces versions plus anciennes ?\n\nOui : seulement si le serveur a été restauré.\nNon : les refuser et prévenir un administrateur du dossier.",
            $"{a.ReplayedFiles} file(s) of \"{a.Name}\" were replaced on the share by an older version than the one this PC already received.\n\n"
            + "Possible causes: server restored from a backup, or someone who put an old version back outside Algosafe to bring back old content.\n"
            + "Until you confirm, these versions are refused (an editor who has the latest version on their PC sends it back automatically).\n\n"
            + "Accept these older versions?\n\nYes: only if the server was restored.\nNo: refuse them and tell an administrator of the folder.");
        if (MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Task.Run(() =>
        {
            try { a.AcceptOlderVersions(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"[{a.Name}] Versions plus anciennes : {ex}"); }
        });
    }

    private void ConfirmHeld(FolderAgent a)
    {
        var text = T($"{a.HeldDeletions} élément(s) de « {a.Name} » ont disparu du partage sans passer par la corbeille d'Algosafe.\n\n"
            + "Causes possibles : suppression directe sur le serveur, droits NTFS modifiés par erreur, restauration incomplète, ou rançongiciel.\n"
            + "Tant que vous ne confirmez pas, ils restent sur ce poste (les fichiers jamais ouverts restent des espaces réservés : "
            + "leur contenu est à récupérer dans une sauvegarde).\n\n"
            + "Ces suppressions étaient-elles voulues ?\n\nOui : les supprimer aussi de ce poste.\nNon : les garder et prévenir un administrateur du dossier.",
            $"{a.HeldDeletions} item(s) of \"{a.Name}\" disappeared from the share without going through the Algosafe recycle bin.\n\n"
            + "Possible causes: direct deletion on the server, NTFS rights changed by mistake, incomplete restore, or ransomware.\n"
            + "Until you confirm, they stay on this PC (files never opened remain placeholders: "
            + "their content must be recovered from a backup).\n\n"
            + "Were these deletions intended?\n\nYes: delete them from this PC too.\nNo: keep them and tell an administrator of the folder.");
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

    private static string Imposed => T(" — imposé par l'installateur ou votre responsable", " — set by the installer or your manager");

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
            Algosafe.Agent.LicenceService.Restore();
            var blockedBefore = Algosafe.Core.Sync.SecureFolder.WriteBlocked;
            var s = Algosafe.Agent.FleetService.Refresh(_config, _log);
            if (Algosafe.Core.Sync.SecureFolder.WriteBlocked is { } blockedNow && blockedNow != blockedBefore)
                _ui.Post(_ => _icon.ShowBalloonTip(15000, T("Algosafe — lecture seule", "Algosafe — read-only"), blockedNow, ToolTipIcon.Warning), null);
            _fleet = s;
            _fleetRole = ComputeFleetRole();
            if (s.PostQuantum == true) _ui.Post(_ => PostQuantumService.Ensure(_config, _log), null);
            RefreshFolderIcons();
            RefreshShareRedirect();
            var fresh = Algosafe.Agent.FleetService.OtherFleets.Where(f => !othersBefore.Contains(f.Fingerprint)).ToList();
            if (_fleetRole == FleetRole.Installer && fresh.Count > 0)
                _ui.Post(_ => _icon.ShowBalloonTip(15000, T("Algosafe — autre parc repéré", "Algosafe — another fleet found"),
                    T($"Un autre parc Algosafe a été repéré ({fresh[0].Path}). Voir « Gérer le parc… » pour le rattacher au vôtre.", $"Another Algosafe fleet was found ({fresh[0].Path}). See \"Manage the fleet…\" to merge it into yours."), ToolTipIcon.Info), null);
            List<FolderAgent> agents;
            lock (_agents) agents = _agents.ToList();
            bool changed = false;
            foreach (var a in agents)
            {
                if (s.OfflineAllowed == false && a.KeepOffline) { a.KeepOffline = false; changed = true; }
                if (s.Paranoid is { } p && a.Link.Paranoid != p)
                {
                    a.Paranoid = p;
                    changed = true;
                    if (p) Task.Run(() => a.PurgePlainCopiesNow("réglages du parc"));
                }
            }
            if (Algosafe.Agent.FleetService.Apply(_config, s)) changed = true;
            if (Installer.IsInstalledCopy) Startup.ApplyAutoStart(); // lancement automatique imposé ou libéré par l'installateur
            if (changed)
            {
                SaveConfig();
                _log("[Parc] Réglages appliqués aux dossiers : " + s.Describe());
                foreach (var a in agents) Task.Run(a.SyncNow);
            }
            if (offDomainBefore != PcIdentity.OffDomainAllowed)
                _ui.Post(_ => _icon.ShowBalloonTip(10000, "Algosafe", T("L'installateur a changé le mode sans domaine : il s'appliquera au prochain démarrage de l'agent.", "The installer changed the no-domain mode: it will apply the next time the agent starts."), ToolTipIcon.Info), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _log("[Parc] " + ex.Message);
        }
        if (refreshMenu) _ui.Post(_ => Refresh(), null);
    }

    private FleetRole ComputeFleetRole()
    {
        if (_config.Folders.Count == 0 && _config.Fleet is null && _config.LastFleet is null) return FleetRole.None;
        if (Algosafe.Agent.FleetService.Identities(_config) is null) return FleetRole.None;
        var path = Algosafe.Agent.FleetService.PathFor(_config);
        var fleet = Algosafe.Agent.FleetService.Load(_config);
        if (fleet is not null) return fleet.Current.Installer(Algosafe.Agent.FleetService.CurrentSid(_config)) is not null ? FleetRole.Installer : FleetRole.None;
        return path is not null && !Algosafe.Core.Fleet.FleetDirectory.Exists(path) ? FleetRole.CanCreate : FleetRole.None;
    }

    /// <summary>Crée les réglages du parc : cette personne en devient le premier installateur.</summary>
    private void CreateFleet()
    {
        var identities = Algosafe.Agent.FleetService.Identities(_config);
        var path = Algosafe.Agent.FleetService.PathFor(_config);
        if (identities is null || path is null) return;
        if (RestoreFleet(identities, path)) return;
        if (MessageBox.Show(
                T("Devenir installateur du parc ?\n\n" +
                "• Vous pourrez imposer des réglages à tous les agents (mode sans domaine, hors ligne, mode parano, mises à jour), avec des exceptions par personne ;\n" +
                "• les nouvelles versions publiées sur GitHub vous seront annoncées, et celles que vous validez seront installées par tous les agents ;\n" +
                "• vous n'aurez accès à aucun dossier pour autant.\n\n" +
                "Chaque poste ne suit les réglages du parc qu'une fois leur empreinte saisie (assistant d'installation, « Réglages… » ou --parc-empreinte).\n\n" +
                $"Emplacement : {path}",
                "Become the fleet installer?\n\n" +
                "• You will be able to enforce settings on every agent (no-domain mode, offline, paranoid mode, updates), with exceptions per person;\n" +
                "• new versions published on GitHub will be announced to you, and those you approve will be installed by every agent;\n" +
                "• you will not get access to any folder.\n\n" +
                "Each PC follows the fleet settings only once their fingerprint is entered (setup wizard, \"Settings…\" or --parc-empreinte).\n\n" +
                $"Location: {path}"), T("Algosafe — installateur", "Algosafe — installer"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            var protector = PcIdentity.For(identities);
            identities.CreateOrRestore(protector);
            using var key = identities.OpenOwn(protector);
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
            MessageBox.Show(T("Les réglages du parc n'ont pas pu être créés : ", "The fleet settings could not be created: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Retient la liste des services vérifiée d'un dossier et son annuaire (0.20.0), pour les retrouver sans dossier relié.</summary>
    private void RememberServices(FolderAgent agent)
    {
        try
        {
            if (ShareLayout.Remember(_config, agent.ServicesPath, agent.Identities.Directory)) _ui.Post(_ => SaveConfig(), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { _log("[Services] Mémoire de la liste : " + ex.Message); }
    }

    /// <summary>
    /// « Services et responsables… » : liste des services du partage du premier dossier (rôles, membres, clés de récupération).
    /// Sans dossier relié (0.20.0) : la dernière liste vérifiée sur ce poste, sinon un dossier du partage à choisir.
    /// </summary>
    internal void ShowServices()
    {
        var a = _agents.FirstOrDefault();
        try
        {
            string path;
            IdentityStore store;
            if (a is not null)
            {
                path = ShareLayout.ServicesPath(_config, a.Link.SharePath);
                store = a.Identities;
                // Liste trouvée plus haut dans le partage : son empreinte d'abord (la fenêtre l'épinglerait sinon sans vérification).
                if (!ShareLayout.ServicesPathChosen(_config, a.Link.SharePath, path) && Algosafe.Core.Services.ServiceDirectory.Exists(path)
                    && !Algosafe.Core.Services.ServiceDirectory.IsPinned(path, PinStore.Default()) && !ServicesFingerprintDialog.Ask(path)) return;
            }
            else
            {
                var remembered = ShareLayout.RememberedServices(_config);
                if (remembered is null || !Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(remembered).TrimEnd('\\', '/'))))
                {
                    remembered = ChooseServicesLocation(remembered);
                    if (remembered is null) return;
                }
                path = remembered;
                if (Algosafe.Core.Services.ServiceDirectory.Exists(path) && !Algosafe.Core.Services.ServiceDirectory.IsPinned(path, PinStore.Default())
                    && !ServicesFingerprintDialog.Ask(path)) return;
                store = new IdentityStore(ShareLayout.DirectoryBeside(_config, path));
            }
            var mySid = PcIdentity.For(store).CurrentUserSid;
            Algosafe.Core.Fleet.FleetDirectory? fleet = null;
            try { fleet = Algosafe.Agent.FleetService.Load(_config); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _log("[Parc] " + ex.Message); }
            using var form = new ServicesForm(path, store, mySid, owner => RecoverFiles(owner), fleet);
            form.ShowDialog();
            if (ShareLayout.Remember(_config, form.ServicesPath, store.Directory)) SaveConfig();
            Task.Run(() => _agents.ForEach(x => x.SyncNow())); // nouvelles clés de récupération appliquées par les administrateurs
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.Text.Json.JsonException)
        {
            _log("[Services] " + ex);
            MessageBox.Show(T("Liste des services indisponible : ", "Department list unavailable: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Aucun dossier relié ni liste connue : le dossier du partage où se trouve (ou se trouvera) la liste des services.</summary>
    private static string? ChooseServicesLocation(string? previous)
    {
        MessageBox.Show(T("Aucun dossier n'est relié à ce poste. Choisissez le dossier du partage qui contient la liste des services " +
                          "(par exemple la racine du partage), ou celui où la créer.",
                          "No folder is linked to this PC. Choose the share folder that contains the department list " +
                          "(for example the root of the share), or the one where to create it."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        using var f = new FolderBrowserDialog { Description = T("Dossier du partage de la liste des services", "Share folder of the department list"), UseDescriptionForTitle = true };
        if (previous is not null) { try { f.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(previous).TrimEnd('\\', '/')) ?? ""; } catch (ArgumentException) { } }
        if (f.ShowDialog() != DialogResult.OK) return null;
        var chosen = f.SelectedPath.TrimEnd('\\', '/');
        return string.Equals(Path.GetFileName(chosen), Algosafe.Core.Services.ServiceDirectory.DefaultName, StringComparison.OrdinalIgnoreCase)
            ? chosen : Path.Combine(chosen, Algosafe.Core.Services.ServiceDirectory.DefaultName);
    }

    /// <summary>
    /// Réglages du parc supprimés du partage (avec les dossiers) alors que ce poste en garde une copie dont cette personne est
    /// installatrice (0.20.0) : propose de les remettre plutôt que d'en créer d'autres (nouvelle empreinte à ressaisir partout).
    /// Renvoie vrai si la question a été posée et traitée.
    /// </summary>
    private bool RestoreFleet(IdentityStore identities, string path)
    {
        var sid = PcIdentity.For(identities).CurrentUserSid;
        Algosafe.Core.Fleet.FleetDirectory.SavedFleet? saved;
        try { saved = Algosafe.Core.Fleet.FleetDirectory.SavedCopies(PinStore.Default()).FirstOrDefault(f => f.Latest.Installer(sid) is not null && f.Latest.MergedInto is null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        if (saved is null) return false;
        var answer = MessageBox.Show(
            T($"Ce poste garde une copie des réglages du parc dont vous êtes installateur (version {saved.Latest.Sequence}, {saved.Latest.Installers.Count} installateur(s)), " +
              $"mais ils ne sont plus sur le partage.\n\nLes remettre ici ({path}) ? Mêmes réglages, mêmes installateurs, même empreinte : les postes qui les suivaient les reconnaissent.\n\n" +
              "Non : créer de nouveaux réglages (nouvelle empreinte à saisir sur chaque poste).",
              $"This PC keeps a copy of the fleet settings you are an installer of (version {saved.Latest.Sequence}, {saved.Latest.Installers.Count} installer(s)), " +
              $"but they are no longer on the share.\n\nPut them back here ({path})? Same settings, same installers, same fingerprint: the PCs that followed them recognise them.\n\n" +
              "No: create new settings (new fingerprint to enter on every PC)."),
            T("Algosafe — réglages du parc", "Algosafe — fleet settings"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.No) return false;
        if (answer == DialogResult.Cancel) return true;
        try
        {
            var fleet = Algosafe.Core.Fleet.FleetDirectory.RestoreFromCopies(PinStore.Default(), saved, path);
            _log($"[Parc] Réglages du parc remis dans {path} (version {fleet.Current.Sequence}, copie de ce poste).");
            ApplyFleet();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            _log("[Parc] Remise impossible : " + ex);
            MessageBox.Show(T("Les réglages du parc n'ont pas pu être remis : ", "The fleet settings could not be put back: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        return true;
    }

    private void ManageFleet()
    {
        var identities = Algosafe.Agent.FleetService.Identities(_config);
        if (identities is null) return;
        try
        {
            var fleet = Algosafe.Agent.FleetService.Load(_config) ?? throw new InvalidOperationException(T("Réglages du parc introuvables.", "Fleet settings not found."));
            List<FolderAgent> agents;
            lock (_agents) agents = _agents.ToList();
            using var form = new FleetForm(fleet, identities, Algosafe.Agent.FleetService.Survey(_config, fleet), _config, OpenInstallerKey,
                agents.Select(a => a.ServicesRecord).FirstOrDefault(r => r is not null));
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
                T("Mode parano pour « " + a.Name + " » :\n\n" +
                "• un fichier n'est déchiffré qu'à l'ouverture, et effacé de ce poste 2 minutes après sa fermeture (au lieu d'une heure) ;\n" +
                "• « Toujours conserver sur cet appareil » n'a plus d'effet ;\n" +
                "• « Disponible hors ligne » garde une copie chiffrée du dossier sur ce poste au lieu des fichiers en clair : sans réseau, " +
                "les fichiers s'ouvrent depuis cette copie (un peu plus lentement) ;\n" +
                "• au verrouillage de la session et à l'arrêt de l'agent, les copies en clair fermées sont effacées.\n\n" +
                "Un fichier modifié reste sur le poste jusqu'à son envoi. Activer ?",
                "Paranoid mode for \"" + a.Name + "\":\n\n" +
                "• a file is decrypted only when opened, and erased from this PC 2 minutes after it is closed (instead of one hour);\n" +
                "• \"Always keep on this device\" no longer has any effect;\n" +
                "• \"Available offline\" keeps an encrypted copy of the folder on this PC instead of plaintext files: without network, " +
                "files open from this copy (a little more slowly);\n" +
                "• when the session is locked and when the agent stops, closed plaintext copies are erased.\n\n" +
                "A modified file stays on the PC until it is sent. Turn on?"),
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
                T("À savoir avant de supprimer la limite :\n\nSi quelqu'un vous retire l'accès, ce poste ne le saura qu'à votre prochaine connexion au partage. " +
                "En cas de vol du poste, les fichiers gardés ici ne sont protégés que par votre session Windows et BitLocker.\n\nSupprimer la limite pour « " + a.Name + " » ?",
                "Before removing the limit:\n\nIf someone removes your access, this PC will only know at your next connection to the share. " +
                "If the PC is stolen, the files kept here are only protected by your Windows session and BitLocker.\n\nRemove the limit for \"" + a.Name + "\"?"),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        a.Link.OfflineDays = days;
        SaveConfig();
        _log($"[{a.Name}] Durée hors ligne : {a.Link.OfflineLabel}");
        Refresh();
    }

    /// <summary>
    /// Qui peut certifier les identités pour ce dossier : installateurs des réglages du parc et responsables de la liste des
    /// services, tels qu'épinglés sur ce poste (aucun si rien n'est épinglé : l'empreinte reste alors demandée).
    /// </summary>
    private CertificationTrust CertificationTrustFor(FolderAgent a)
    {
        Algosafe.Core.Fleet.FleetRecord? fleet = null;
        try { fleet = Algosafe.Agent.FleetService.Load(_config)?.Current; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { _log("[Certification] Réglages du parc illisibles : " + ex.Message); }
        return new CertificationTrust(fleet, a.ServicesRecord);
    }

    private void ShowShare(FolderAgent a)
    {
        try
        {
            using var form = new ShareForm(a.Name, a.Access(), a.MySid, () => Task.Run(a.SyncNow), CertificationTrustFor(a));
            form.ShowDialog();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(T("Liste d'accès indisponible : ", "Access list unavailable: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// Empreinte de la clé de signature de l'utilisateur, à lire de vive voix à l'administrateur qui l'ajoute.
    /// Si l'utilisateur n'a pas encore de clé, elle est créée dans l'annuaire du partage (aucun droit particulier).
    /// </summary>
    /// <summary>Vérification complète en arrière-plan ; le résultat s'affiche à la fin (problèmes détaillés dans le journal).</summary>
    private void VerifyFolder(FolderAgent a)
    {
        // Fenêtre d'avancement (masquable) : la vérification relit tout le dossier et peut durer longtemps.
        string text = "";
        var icon = MessageBoxIcon.Information;
        WorkProgressForm.Start(T($"Vérification de « {a.Name} »", $"Checking \"{a.Name}\""),
            T("Chaque fichier est relu et sa signature vérifiée, sans rien modifier. Vous pouvez masquer cette fenêtre : la vérification continue.",
              "Each file is read back and its signature checked, without changing anything. You can hide this window: the check goes on."),
            f =>
        {
            try
            {
                var r = a.Verify(f.Display);
                if (r is null) { text = T("Partage injoignable : vérification impossible.", "Share unreachable: cannot check."); icon = MessageBoxIcon.Warning; }
                else
                {
                    text = T($"{r.Files} fichier(s), {r.Versions} version(s) précédente(s), {r.TrashFiles} fichier(s) en corbeille et " +
                           $"{r.ActivityEntries} événement(s) d'activité vérifiés.\n\n",
                           $"{r.Files} file(s), {r.Versions} previous version(s), {r.TrashFiles} file(s) in the recycle bin and " +
                           $"{r.ActivityEntries} activity event(s) checked.\n\n");
                    if (r.Ok) text += T("Aucun problème : toutes les signatures sont valides.", "No problem: all signatures are valid.");
                    else
                    {
                        icon = MessageBoxIcon.Warning;
                        text += T($"{r.Problems.Count} problème(s) :\n", $"{r.Problems.Count} problem(s):\n") + string.Join("\n", r.Problems.Take(15).Select(p => "• " + p)) +
                                (r.Problems.Count > 15 ? T($"\n… et {r.Problems.Count - 15} autre(s), voir le journal de l'agent.", $"\n… and {r.Problems.Count - 15} more, see the agent log.") : "") +
                                T("\n\nPrévenez un administrateur du dossier.", "\n\nTell an administrator of the folder.");
                    }
                }
            }
            catch (Exception ex) { text = T("Vérification interrompue : ", "Check interrupted: ") + ex.Message; icon = MessageBoxIcon.Warning; }
        }, _ => MessageBox.Show(text, $"Algosafe : {a.Name}", MessageBoxButtons.OK, icon));
    }

    /// <summary>
    /// Poste d'un parc, à la première ouverture après l'installation (puis à chaque nouvelle clé) : la clé de signature est
    /// créée dans l'annuaire du parc et son code de certification affiché, pour que l'installateur, présent, le note et
    /// certifie ensuite cette identité depuis « Gérer le parc… » (0.44.0). Rien n'est montré si elle est déjà certifiée.
    /// </summary>
    private void OfferCertificationCode()
    {
        try
        {
            var fleet = Algosafe.Agent.FleetService.Load(_config);
            var store = Algosafe.Agent.FleetService.Identities(_config);
            if (fleet is null || store is null) return;
            if (!PcIdentity.HasOffDomainIdentity && !PcIdentity.IsDomainJoined()) return; // identité sans domaine pas encore créée : sa propre fenêtre s'en charge
            var protector = PcIdentity.For(store);
            var record = store.Find(protector.CurrentUserSid);
            if (record is null)
            {
                if (OffDomainIdentity.IsKeyId(protector.CurrentUserSid)) return;
                bool restored;
                (record, restored) = store.CreateOrRestore(protector);
                _log((restored ? "Clé de signature de ce compte remise (copie du poste) dans " : "Clé de signature créée dans ") + store.Directory);
            }
            // Comme « Mon empreinte » : la clé montrée est celle que ce poste sait ouvrir, pas seulement celle de l'annuaire.
            if (!OffDomainIdentity.IsKeyId(record.Sid)) { using var mine = store.OpenOwn(protector); }
            var fingerprint = FolderAccess.Fingerprint(record.PublicKey);
            if (_config.CertificationCodeShown == fingerprint) return;
            List<FolderAgent> agents;
            lock (_agents) agents = _agents.ToList();
            var trust = new CertificationTrust(fleet.Current, agents.Select(a => a.ServicesRecord).FirstOrDefault(r => r is not null));
            _config.CertificationCodeShown = fingerprint;
            SaveConfig();
            if (CertificateStore.For(store).Valid(record.Sid, record.PublicKey, trust) is not null) return;
            var who = People.Name(record.Sid);
            MessageBox.Show(T($"Code de certification de {who} :\n\n{fingerprint}\n\nMontrez-le à l'installateur s'il est là (il peut le noter ou le photographier), " +
                              "ou lisez-le de vive voix à votre responsable. Une fois votre identité certifiée, vos collègues du parc vous partageront des dossiers " +
                              "sans vous demander ce code. Il reste dans le menu de l'icône > « Mon empreinte… ». Ne l'envoyez pas par courriel.",
                              $"Certification code of {who}:\n\n{fingerprint}\n\nShow it to the installer if they are here (they can note it or take a photo), " +
                              "or read it aloud to your manager. Once your identity is certified, your colleagues in the fleet will share folders with you " +
                              "without asking for this code. It stays in the icon menu > \"My fingerprint…\". Do not send it by email."),
                T("Algosafe — code de certification", "Algosafe — certification code"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                       or ArgumentException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            _log("[Certification] Code non affiché : " + ex.Message);
        }
    }

    private void ShowMyFingerprint()
    {
        var store = _agents.Select(a => a.Identities).FirstOrDefault()
            ?? (_config.Directory is { } d ? new IdentityStore(d) : null)
            ?? Algosafe.Agent.FleetService.Identities(_config);
        if (store is null)
        {
            MessageBox.Show(T("Aucun dossier relié : votre clé sera créée lors de l'ajout de votre premier dossier, ou avec « algosafe identite creer --annuaire <annuaire du partage> ».", "No linked folder: your key will be created when you add your first folder, or with \"algosafe identite creer --annuaire <share directory>\"."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            var protector = PcIdentity.For(store);
            var record = store.Find(protector.CurrentUserSid);
            if (record is null && PcIdentity.HasOffDomainIdentity)
                throw new IOException(T("Votre fiche n'a pas pu être publiée dans l'annuaire du partage (droits d'écriture ?).", "Your record could not be published in the share directory (write rights?)."));
            if (record is null)
            {
                if (MessageBox.Show(T("Vous n'avez pas encore de clé de signature Algosafe. La créer maintenant ?", "You do not have an Algosafe signing key yet. Create it now?"), "Algosafe",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                bool restored;
                (record, restored) = store.CreateOrRestore(protector);
                _log((restored ? "Clé de signature de ce compte remise (copie du poste) dans " : "Clé de signature créée dans ") + store.Directory);
            }
            // Compte du domaine : la clé affichée est celle que ce poste sait ouvrir et a mémorisée, pas seulement celle de
            // l'annuaire (une fiche fabriquée afficherait sinon l'empreinte de son auteur, et la vérification de vive voix passerait).
            if (!OffDomainIdentity.IsKeyId(record.Sid)) { using var mine = store.OpenOwn(protector); }
            var who = record.Name is { } n ? $"{n} ({record.Sid})\n\n" : "";
            MessageBox.Show(T($"{who}Votre empreinte :\n\n{FolderAccess.Fingerprint(record.PublicKey)}\n\nLisez-la de vive voix (ou en face à face) à l'administrateur " +
                            "du dossier qui vous ajoute, ou à l'installateur du parc pour qu'il certifie votre identité une fois pour toutes. Ne l'envoyez pas par courriel.",
                            $"{who}Your fingerprint:\n\n{FolderAccess.Fingerprint(record.PublicKey)}\n\nRead it aloud (or face to face) to the administrator " +
                            "of the folder who adds you, or to the fleet installer so they certify your identity once and for all. Do not send it by email."), T("Algosafe — mon empreinte", "Algosafe — my fingerprint"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(T("Clé de signature indisponible : ", "Signing key unavailable: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// Une utilisation de clé de récupération mérite une fenêtre, pas seulement une bulle (qui peut passer inaperçue).
    /// </summary>
    private void ShowNotices(FolderAgent a, IReadOnlyList<Algosafe.Core.Recovery.NoticeReport> notices, bool isNew)
    {
        if (notices.Count == 0) { MessageBox.Show(T($"Aucune clé de récupération n'a été utilisée sur « {a.Name} ».", $"No recovery key has been used on \"{a.Name}\"."), "Algosafe"); return; }
        var lines = notices.TakeLast(15).Select(r => "• " + r.Describe());
        var header = isNew
            ? T($"Une clé de récupération a été utilisée sur le dossier « {a.Name} », dont vous êtes administrateur :", $"A recovery key was used on the folder \"{a.Name}\", which you administer:")
            : T($"Utilisations des clés de récupération sur « {a.Name} » :", $"Recovery key uses on \"{a.Name}\":");
        var footer = notices.Any(r => !r.Valid)
            ? T("\n\nUn avis non vérifiable peut signaler une tentative de falsification : prévenez le responsable de service.", "\n\nA notice that cannot be verified may indicate a forgery attempt: tell the service manager.")
            : T("\n\nSi cette utilisation n'était pas prévue, contactez le détenteur de la clé.", "\n\nIf this use was not planned, contact the key holder.");
        MessageBox.Show(header + "\n\n" + string.Join("\n", lines) + footer, T("Algosafe — clé de récupération", "Algosafe — recovery key"),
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

    private bool _disposed;

    /// <summary>
    /// Arrête tout. Appelé par « Quitter » (ou après une mise à jour) puis encore à la sortie de <c>RunTray</c> :
    /// le second appel ne fait rien.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { SecureClipboard.ClearNow(); } catch (ThreadStateException) { } // code copié encore dans le presse-papiers
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _explorer.Dispose();
        _updates.Dispose();
        _releases.Dispose();
        _fleetTimer.Dispose();
        _roamingTimer?.Dispose();
        _backup.Dispose();
        foreach (var a in _agents) { try { a.Dispose(); } catch (Exception ex) { _log("Arrêt : " + ex.Message); } }
        _agents.Clear();
        _dashboard?.Close();
        _icon.Visible = false;
        _icon.Dispose();
    }
}
