using System.Diagnostics;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Installation dans le profil de l'utilisateur, sans droit administrateur :
/// <c>%LOCALAPPDATA%\Algosafe\programme</c> reçoit algosafe-agent.exe (et algosafe.exe s'il est à côté),
/// la clé HKCU\...\Run lance l'agent à l'ouverture de session (désactivable, voir <see cref="Startup"/>), un raccourci est
/// ajouté au menu Démarrer (et au Bureau si demandé). Les mises à jour signées remplacent ensuite ces fichiers.
/// La désinstallation ne touche ni à l'identité, ni aux clés, ni au partage : seulement au programme et aux dossiers locaux.
/// </summary>
internal static class Installer
{
    public const string AgentExe = "algosafe-agent.exe", CliExe = "algosafe.exe";
    /// <summary>Entrée « Applications installées » de Windows, pour ce seul utilisateur (sans droit administrateur).</summary>
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Algosafe";

    public static string InstallDir => Path.Combine(AgentConfig.AppData, "programme");
    public static string InstalledAgent => Path.Combine(InstallDir, AgentExe);

    /// <summary>Le programme lancé est-il la copie installée ?</summary>
    public static bool IsInstalledCopy =>
        string.Equals(Path.GetFullPath(Environment.ProcessPath ?? ""), Path.GetFullPath(InstalledAgent), StringComparison.OrdinalIgnoreCase);

    /// <param name="progress">Avancement de la copie du programme (octets), pour la fenêtre de l'assistant.</param>
    /// <param name="step">Étape en cours (« Copie du programme… »), pour la même fenêtre.</param>
    public static int Install(bool force, Action<string> say, string? services = null, string? fingerprint = null, bool desktopShortcut = false,
                              IProgress<Core.Text.WorkProgress>? progress = null, Action<string>? step = null)
    {
        if (services is not null)
        {
            if (fingerprint is null) throw new ArgumentException(T("--services demande aussi --empreinte (affichée par « algosafe services creer »).", "--services also requires --empreinte (shown by \"algosafe services creer\")."));
            // Partage injoignable : l'empreinte complète est épinglée sans lecture, la liste sera vérifiée à sa première lecture (0.41.0).
            if (Core.Services.ServiceDirectory.PinAtInstall(services, Core.Keys.PinStore.Default(), fingerprint) is { } d)
                say(T($"Liste des services épinglée : {services} (version {d.Current.Sequence}).", $"Service list pinned: {services} (version {d.Current.Sequence})."));
            else
                say(T($"Liste des services injoignable pour l'instant ({services}) : son empreinte est épinglée, elle sera vérifiée dès que ce poste atteindra le partage.",
                      $"Department list unreachable for now ({services}): its fingerprint is pinned, it will be checked as soon as this PC reaches the share."));
        }
        var source = Path.GetDirectoryName(Environment.ProcessPath) ?? throw new InvalidOperationException(T("Emplacement du programme inconnu.", "Unknown program location."));
        if (IsInstalledCopy) { say(T("Ce programme est déjà la copie installée.", "This program is already the installed copy.")); Startup.ApplyAutoStart(InstalledAgent); return 0; }

        var current = InstalledVersion();
        var incoming = new Version(Program.Version);
        if (current is not null && current > incoming && !force)
        {
            say(T($"Une version plus récente est déjà installée ({current}, celle-ci : {incoming}). Rien n'est changé. Ajoutez --forcer pour revenir en arrière.", $"A newer version is already installed ({current}, this one: {incoming}). Nothing is changed. Add --forcer to go back."));
            return 1;
        }

        if (MachineInstall.Refused) MachineInstall.Refused = false; // réinstallé exprès par ce compte
        step?.Invoke(T("Arrêt de l'agent déjà lancé…", "Stopping the running agent…"));
        bool stopped = StopOtherAgents(say);
        try { CopyProgram(source, incoming, say, progress, step); }
        catch when (stopped && File.Exists(InstalledAgent))
        {
            // Copie impossible (disque plein, clé USB retirée) : la version en place est entière, elle repart.
            try { using var again = Process.Start(new ProcessStartInfo(InstalledAgent) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { say(ex.Message); }
            say(T("Installation interrompue : l'agent déjà installé a été relancé.", "Installation interrupted: the agent already installed was started again."));
            throw;
        }
        step?.Invoke(T("Démarrage automatique, raccourcis et menu de l'Explorateur…", "Automatic start, shortcuts and Explorer menu…"));
        Startup.ApplyAutoStart(InstalledAgent);
        say(Startup.AutoStartEnabled ? T("Lancement automatique à l'ouverture de session : activé.", "Automatic start at sign-in: on.")
            : T("Lancement automatique à l'ouverture de session : désactivé.", "Automatic start at sign-in: off."));
        try
        {
            Startup.CreateShortcuts(desktopShortcut);
            say(desktopShortcut ? T("Raccourcis Algosafe : menu Démarrer et Bureau.", "Algosafe shortcuts: Start menu and Desktop.")
                : T("Raccourci Algosafe : menu Démarrer.", "Algosafe shortcut: Start menu."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        { say(T("Raccourci non créé : ", "Shortcut not created: ") + ex.Message); }
        RegisterUninstall(incoming);
        say(T("Ajouté à « Applications installées » de Windows (désinstallation en un clic).", "Added to Windows \"Installed apps\" (one-click uninstall)."));
        try
        {
            ExplorerMenu.Register(InstalledAgent);
            FolderIcon.EnsureIconFile();
            say(T("Clic droit de l'Explorateur : « Ajouter à Algosafe… » (sous Windows 11 : « Afficher plus d'options »).", "Explorer right-click: \"Add to Algosafe…\" (on Windows 11: \"Show more options\")."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { say(T("Entrée du clic droit non créée : ", "Right-click entry not created: ") + ex.Message); }
        Process.Start(new ProcessStartInfo(InstalledAgent) { UseShellExecute = true });
        say(T($"Agent {incoming} installé et démarré (icône près de l'horloge).", $"Agent {incoming} installed and started (icon next to the clock)."));
        return 0;
    }

    private static void CopyProgram(string source, Version incoming, Action<string> say, IProgress<Core.Text.WorkProgress>? progress, Action<string>? step)
    {
        Directory.CreateDirectory(InstallDir);
        // Copie par blocs avec avancement : l'agent autonome fait plus de 100 Mo, long depuis une clé USB ou un partage.
        var sizes = new[] { AgentExe, CliExe }.Select(n => n == AgentExe ? Environment.ProcessPath! : Path.Combine(source, n))
            .Select(f => File.Exists(f) ? new FileInfo(f).Length : 0).ToArray();
        var counter = new Core.Text.ProgressCounter(progress, sizes.Sum(), items: 0);
        step?.Invoke(T("Copie du programme sur ce PC…", "Copying the program to this PC…"));
        int index = -1;
        foreach (var name in new[] { AgentExe, CliExe })
        {
            index++;
            // L'agent copié est le programme en cours, quel que soit son nom : un navigateur nomme le second téléchargement
            // « algosafe-agent (1).exe », et le « algosafe-agent.exe » voisin peut être une ancienne version.
            var from = name == AgentExe ? Environment.ProcessPath! : Path.Combine(source, name);
            if (!File.Exists(from))
            {
                if (name == AgentExe) throw new FileNotFoundException(T("algosafe-agent.exe introuvable à côté de ce programme.", "algosafe-agent.exe not found next to this program."), from);
                say(T($"{name} absent à côté de l'agent : non installé (facultatif).", $"{name} missing next to the agent: not installed (optional)."));
                continue;
            }
            if (name != AgentExe && FileVersion(from) is { } other && other != incoming)
            {
                say(T($"{name} à côté de l'agent est en version {other}, pas {incoming} : non installé.", $"{name} next to the agent is version {other}, not {incoming}: not installed."));
                counter.Grow(-sizes[index]);
                continue;
            }
            var to = Path.Combine(InstallDir, name);
            counter.Begin(0, name, sizes[index], sizes[index]);
            Core.Text.ProgressCopy.CopyFile(from, to, counter.Add);
            counter.End();
            Unblock(to);
            say(T($"Copié : {to}", $"Copied: {to}"));
        }
    }

    public static int Uninstall(AgentConfig config, Action<string> say)
    {
        StopOtherAgents(say);
        foreach (var link in config.Folders)
        {
            link.DeleteMirror();
            try { FolderIcon.Remove(Path.Combine(config.Root, link.LocalName)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            try { CloudFiles.SyncRoot.Unregister(Path.Combine(config.Root, link.LocalName)); say(T($"Dossier local détaché : {link.LocalName}", $"Local folder detached: {link.LocalName}")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { say($"{link.LocalName} : {ex.Message}"); }
            // Réinstaller retrouve tout : les fichiers jamais ouverts, effacés par Windows, seront recréés, pas supprimés du partage.
            link.ForgetRemovedPlaceholders(Path.Combine(config.Root, link.LocalName));
        }
        try { ShareRedirect.RemoveAllJunctions(); ShareRedirect.RemoveIntranetEntries(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { say(T("Liens du dossier transparent : ", "Transparent folder links: ") + ex.Message); }
        Startup.RemoveAutoStart();
        say(T("Lancement automatique : retiré.", "Automatic start: removed."));
        ExplorerMenu.Unregister();
        say(T("Clic droit de l'Explorateur : retiré.", "Explorer right-click: removed."));
        try { NavigationPane.Unregister(); say(T("Volet de navigation de l'Explorateur : entrée « Algosafe » retirée.", "Explorer navigation pane: \"Algosafe\" entry removed.")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { say(T("Entrée du volet de navigation : ", "Navigation pane entry: ") + ex.Message); }
        Startup.RemoveShortcuts(say);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        if (MachineInstall.Installed)
        {
            MachineInstall.Refused = true; // installé pour tous les comptes : ne pas le réinstaller à la prochaine session
            say(T("Algosafe est aussi installé pour tous les comptes de ce PC : il ne sera plus réinstallé pour vous à l'ouverture de session.",
                  "Algosafe is also installed for all accounts of this PC: it will no longer be reinstalled for you at sign-in."));
        }
        if (!IsInstalledCopy && Directory.Exists(InstallDir))
        {
            foreach (var f in Directory.GetFiles(InstallDir))
                try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { say(T($"Non supprimé : {f} ({ex.Message})", $"Not deleted: {f} ({ex.Message})")); }
        }
        else if (IsInstalledCopy)
        {
            // Ce programme tourne depuis le dossier à supprimer : un processus détaché l'efface juste après sa fin.
            var script = $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; Start-Sleep -Seconds 1; " +
                         $"Remove-Item -LiteralPath '{InstallDir.Replace("'", "''")}' -Recurse -Force -ErrorAction SilentlyContinue";
            Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"{script}\"")
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            say(T("Programme : supprimé dès la fermeture de cette fenêtre.", "Program: deleted as soon as this window closes."));
        }
        say(T($"Conservés : votre identité et vos clés ({AgentConfig.AppData}), la liste des dossiers (agent.json), "
            + $"les dossiers locaux ({config.Root}) et tout le partage. Réinstaller l'agent retrouve tout.",
            $"Kept: your identity and keys ({AgentConfig.AppData}), the folder list (agent.json), "
            + $"the local folders ({config.Root}) and the whole share. Reinstalling the agent finds everything again."));
        return 0;
    }

    /// <summary>Entrée dans Paramètres, Applications installées : « Désinstaller » lance la désinstallation avec fenêtre.</summary>
    /// <summary>
    /// Au démarrage de la copie installée : « Applications installées » affiche la version qui tourne (une mise à jour
    /// automatique remplace le programme sans repasser par Install).
    /// </summary>
    public static void RefreshUninstallEntry(Action<string> log)
    {
        if (!IsInstalledCopy) return;
        try
        {
            using (var existing = Registry.CurrentUser.OpenSubKey(UninstallKey))
                if (existing is null || existing.GetValue("DisplayVersion") as string == Program.Version) return; // désinstallé à la main, ou déjà à jour
            RegisterUninstall(new Version(Program.Version));
            log($"« Applications installées » : version {Program.Version}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { log("Entrée « Applications installées » non mise à jour : " + ex.Message); }
    }

    private static void RegisterUninstall(Version version)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "Algosafe");
        key.SetValue("DisplayVersion", version.ToString());
        key.SetValue("Publisher", "Algosafe (logiciel libre, EUPL 1.2)");
        key.SetValue("DisplayIcon", InstalledAgent);
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("UninstallString", $"\"{InstalledAgent}\" desinstaller --fenetre");
        key.SetValue("URLInfoAbout", "https://algosafe.fr/");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        try { key.SetValue("EstimatedSize", (int)(Directory.GetFiles(InstallDir).Sum(f => new FileInfo(f).Length) / 1024), RegistryValueKind.DWord); }
        catch (IOException) { }
    }

    /// <summary>Désinstallation avec fenêtres (Applications installées, menu de l'icône) : confirmation, puis compte rendu.</summary>
    public static int UninstallWithWindow(AgentConfig config)
    {
        Application.EnableVisualStyles();
        if (MessageBox.Show(
                T("Désinstaller Algosafe de ce PC ?\n\n" +
                "Le programme, le lancement automatique, les raccourcis et les dossiers locaux synchronisés sont retirés.\n" +
                "Restent en place : vos fichiers chiffrés sur le partage, votre identité et vos clés (pour réinstaller plus tard " +
                "sans rien perdre).\n\nLes fichiers ouverts depuis Algosafe doivent être fermés.",
                "Uninstall Algosafe from this PC?\n\n" +
                "The program, the automatic start, the shortcuts and the synchronised local folders are removed.\n" +
                "Kept: your encrypted files on the share, your identity and your keys (to reinstall later " +
                "without losing anything).\n\nFiles opened from Algosafe must be closed."),
                T("Désinstaller Algosafe", "Uninstall Algosafe"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return 1;
        var lines = new List<string>();
        try
        {
            WorkProgressForm.Run(null, T("Désinstallation d'Algosafe", "Uninstalling Algosafe"), null, f =>
                Uninstall(config, line => { lines.Add(line); f.Display.Report(new Core.Text.WorkProgress(0, 0, Name: line)); }), sta: true);
            MessageBox.Show(T("Algosafe est désinstallé.\n\n", "Algosafe is uninstalled.\n\n") + string.Join("\n", lines), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(T("Désinstallation incomplète : ", "Uninstall incomplete: ") + ex.Message + "\n\n" + string.Join("\n", lines), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    public static Version? InstalledVersion() => File.Exists(InstalledAgent) ? FileVersion(InstalledAgent) : null;

    internal static Version? FileVersion(string path) =>
        Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out var parsed) ? parsed : null;

    /// <summary>Arrête les autres agents ; vrai si l'un d'eux tournait.</summary>
    private static bool StopOtherAgents(Action<string> say)
    {
        bool any = false;
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AgentExe)))
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try { p.Kill(); p.WaitForExit(10_000); any = true; say(T($"Agent en cours arrêté (processus {p.Id}).", $"Running agent stopped (process {p.Id}).")); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return any;
    }

    /// <summary>Retire la marque « provient d'Internet » (sinon SmartScreen peut bloquer le lancement silencieux).</summary>
    private static void Unblock(string path)
    {
        try { File.Delete(path + ":Zone.Identifier"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { }
    }
}
