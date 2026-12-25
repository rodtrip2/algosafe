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
///   algosafe-agent essais [dossier] [--partage <dossier>]  batterie d'essais sur des fichiers fictifs, résultats dans un .txt (Bureau par défaut)
///   algosafe-agent diagnostic                       ouvre chaque dossier, synchronise une fois et affiche le détail
/// </summary>
internal static class Program
{
    private static string LogPath => Path.Combine(AgentConfig.AppData, "agent.log");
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
        if (args is [SelfTest.CopyCommand, var copyFrom, var copyTo]) return SelfTest.Copy(copyFrom, copyTo);
        if (args is [SelfTest.Command, ..]) return SelfTest.Run(args);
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
                    return AddFolder(config, args);
                case "retirer" when args.Length >= 2:
                    return RemoveFolder(config, args);
                case "emplacement" when args.Length >= 3:
                    return ChangeLocation(config, args);
                case "icone-partage" when args.Length >= 2:
                    return SetShareIcon(config, args);
                case "partage-transparent" when args.Length >= 2:
                    return SetTransparentShare(config, args);
                case "hors-ligne" when args.Length >= 3:
                    return SetOffline(config, args);
                case "parano" when args.Length >= 3:
                    return SetParanoid(config, args);
                case "diagnostic":
                    return Diagnose(config);
                case "rapport":
                    return Report(config, args);
                case "installer" when args.Contains(MachineInstall.Option):
                    return MachineInstall.Install(args, Console.WriteLine);
                case "desinstaller" when args.Contains(MachineInstall.Option):
                    return MachineInstall.Uninstall(Console.WriteLine);
                case "installer":
                    return Install(config, args);
                case "desinstaller":
                    return args.Contains("--fenetre") ? Installer.UninstallWithWindow(config) : Installer.Uninstall(config, Console.WriteLine);
                case "sauvegarde" when args.Length >= 2:
                    return SetBackup(config, args);
                case "liste":
                    foreach (var f in config.Folders) Console.WriteLine($"{f.LocalName,-25} {f.SharePath}{(f.Offline ? T("  (hors ligne)", "  (offline)") : "")}{(f.Paranoid ? "  (parano)" : "")}");
                    if (config.Folders.Count == 0) Console.WriteLine(T("Aucun dossier. Utilisez : algosafe-agent ajouter <dossier du partage>", "No folder. Use: algosafe-agent ajouter <share folder>"));
                    return 0;
                default:
                    Console.WriteLine("Usage : algosafe-agent [installer [--services <liste> --empreinte <hex>] [--parc <dossier> --parc-empreinte <hex>] [--demarrage-auto oui|non] [--bureau oui] [--forcer] | desinstaller | ajouter <dossier du partage> [nom local] [--hors-ligne] | retirer <nom local> | emplacement <nom local> <nouveau chemin> | hors-ligne <nom local> oui|non | parano <nom local> oui|non | icone-partage oui|non | partage-transparent oui|non | sauvegarde <disque>|non | liste | diagnostic | rapport [dossier] | essais [dossier] [--partage <dossier>]]");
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

    /// <summary>Relie un dossier du partage à ce poste (après vérification de l'accès).</summary>
    private static int AddFolder(AgentConfig config, string[] args)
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

    private static bool OtherAgentRunning()
    {
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Installer.AgentExe)))
            using (p) if (p.Id != Environment.ProcessId && p.SessionId == System.Diagnostics.Process.GetCurrentProcess().SessionId) return true;
        return false;
    }

    /// <summary>Retire un dossier de ce poste sans toucher au partage.</summary>
    private static int RemoveFolder(AgentConfig config, string[] args)
    {
        var link = FindLink(config, args[1]);
        // Retirer désinscrit la racine, ce qui efface les fichiers jamais ouverts : l'agent en cours les croirait supprimés
        // et les supprimerait du partage. Le retrait passe donc par l'agent lui-même, ou se fait agent arrêté.
        if (OtherAgentRunning())
        {
            Console.WriteLine(T("L'agent Algosafe est en cours d'exécution : retirez le dossier depuis son menu (icône près de l'horloge, ce dossier, « Retirer de cet ordinateur… »), ou quittez l'agent puis relancez cette commande.",
                "The Algosafe agent is running: remove the folder from its menu (icon next to the clock, this folder, \"Remove from this computer…\"), or quit the agent and run this command again."));
            return 1;
        }
        config.Folders.Remove(link);
        config.Save();
        try { CloudFiles.SyncRoot.Unregister(Path.Combine(config.Root, link.LocalName)); } catch (IOException) { }
        link.ForgetRemovedPlaceholders(Path.Combine(config.Root, link.LocalName));
        link.DeleteMirror();
        try { FolderIcon.Remove(Path.Combine(config.Root, link.LocalName)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try { if (link.FolderId is { } lid) ShareRedirect.RemoveJunction(lid); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Console.WriteLine("Dossier retiré. Les fichiers chiffrés du partage ne sont pas touchés ; vous pouvez supprimer le dossier local.");
        return 0;
    }

    /// <summary>Nouvel emplacement réseau d'un dossier déplacé sur le partage (même identifiant exigé).</summary>
    private static int ChangeLocation(AgentConfig config, string[] args)
    {
        // Dossier déplacé sur le partage (0.38.0) : nouveau chemin réseau, même identifiant exigé.
        var link = FindLink(config, args[1]);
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

    /// <summary>Icône « dossier Algosafe » sur les dossiers du partage, ou retrait.</summary>
    private static int SetShareIcon(AgentConfig config, string[] args)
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

    /// <summary>Dossiers du partage « transparents » (raccourci vers la copie du poste), ou retour à la normale.</summary>
    private static int SetTransparentShare(AgentConfig config, string[] args)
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

    /// <summary>Disponible hors ligne et durée sans contact avec le partage.</summary>
    private static int SetOffline(AgentConfig config, string[] args)
    {
        var link = FindLink(config, args[1]);
        link.Offline = args[2] is "oui" or "on" or "1";
        var j = Array.IndexOf(args, "--jours");
        if (j > 0 && j + 1 < args.Length)
            link.OfflineDays = args[j + 1] switch { "7" => null, "14" => 14, "30" => 30, "illimite" or "sans-limite" => 0,
                _ => throw new ArgumentException(T("Durée : 7, 14, 30 ou illimite.", "Duration: 7, 14, 30 or illimite.")) };
        config.Save();
        Console.WriteLine(T($"« {link.LocalName} » : disponible hors ligne {(link.Offline ? "oui" : "non")}, durée {link.OfflineLabel}. Relancez l'agent pour l'appliquer (ou utilisez le menu de l'icône).", $"\"{link.LocalName}\": available offline {(link.Offline ? "yes" : "no")}, duration {link.OfflineLabel}. Restart the agent to apply it (or use the icon menu)."));
        return 0;
    }

    /// <summary>Mode parano d'un dossier.</summary>
    private static int SetParanoid(AgentConfig config, string[] args)
    {
        var link = FindLink(config, args[1]);
        link.Paranoid = args[2] is "oui" or "on" or "1";
        config.Save();
        Console.WriteLine(T($"« {link.LocalName} » : mode parano {(link.Paranoid ? "oui (aucune copie en clair gardée sur ce poste ; hors ligne = copie chiffrée)" : "non")}. Relancez l'agent pour l'appliquer (ou utilisez le menu de l'icône).", $"\"{link.LocalName}\": paranoid mode {(link.Paranoid ? "on (no plaintext copy kept on this PC; offline = encrypted copy)" : "off")}. Restart the agent to apply it (or use the icon menu)."));
        return 0;
    }

    /// <summary>Rapport de diagnostic masqué.</summary>
    private static int Report(AgentConfig config, string[] args)
    {
        var zip = DiagnosticReport.Create(config, LogPath, args.Length >= 2 ? args[1] : null);
        Console.WriteLine(T($"Rapport créé (noms, chemins, SID et codes masqués) : {zip}", $"Report created (names, paths, SIDs and codes masked): {zip}"));
        return 0;
    }

    /// <summary>Installation sur ce poste avec ses options (dossier local, parc, sans domaine, lancement automatique).</summary>
    private static int Install(AgentConfig config, string[] args)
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

    /// <summary>Disque de sauvegarde quotidienne, ou arrêt.</summary>
    private static int SetBackup(AgentConfig config, string[] args)
    {
        config.Backup = args[1] is "non" or "aucun" ? null : Path.GetFullPath(args[1]);
        config.Save();
        Console.WriteLine(config.Backup is null ? T("Sauvegarde automatique désactivée.", "Automatic backup disabled.")
            : T($"Sauvegarde quotidienne sur {config.Backup} dès que le disque est branché. Relancez l'agent pour l'appliquer.",
                $"Daily backup to {config.Backup} whenever the disk is plugged in. Restart the agent to apply it."));
        return 0;
    }

    /// <summary>Dossier relié à ce poste, par son nom local.</summary>
    private static FolderLink FindLink(AgentConfig config, string name) =>
        config.Folders.FirstOrDefault(f => string.Equals(f.LocalName, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(T($"Aucun dossier local « {name} ».", $"No local folder \"{name}\"."));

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
