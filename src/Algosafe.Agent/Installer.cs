using System.Diagnostics;
using Microsoft.Win32;

namespace Algosafe.Agent;

/// <summary>
/// Installation dans le profil de l'utilisateur, sans droit administrateur :
/// <c>%LOCALAPPDATA%\Algosafe\programme</c> reçoit algosafe-agent.exe (et algosafe.exe s'il est à côté),
/// la clé HKCU\...\Run lance l'agent à l'ouverture de session. Les mises à jour signées remplacent ensuite ces fichiers.
/// La désinstallation ne touche ni à l'identité, ni aux clés, ni au partage : seulement au programme et aux dossiers locaux.
/// </summary>
internal static class Installer
{
    public const string AgentExe = "algosafe-agent.exe", CliExe = "algosafe.exe";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunValue = "Algosafe";
    /// <summary>Entrée « Applications installées » de Windows, pour ce seul utilisateur (sans droit administrateur).</summary>
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Algosafe";

    public static string InstallDir => Path.Combine(AgentConfig.AppData, "programme");
    public static string InstalledAgent => Path.Combine(InstallDir, AgentExe);

    /// <summary>Le programme lancé est-il la copie installée ?</summary>
    public static bool IsInstalledCopy =>
        string.Equals(Path.GetFullPath(Environment.ProcessPath ?? ""), Path.GetFullPath(InstalledAgent), StringComparison.OrdinalIgnoreCase);

    public static int Install(bool force, Action<string> say, string? services = null, string? fingerprint = null)
    {
        if (services is not null)
        {
            if (fingerprint is null) throw new ArgumentException("--services demande aussi --empreinte (affichée par « algosafe services creer »).");
            var d = Core.Services.ServiceDirectory.PinExplicit(services, Core.Keys.PinStore.Default(), fingerprint);
            say($"Liste des services épinglée : {services} (version {d.Current.Sequence}).");
        }
        var source = Path.GetDirectoryName(Environment.ProcessPath) ?? throw new InvalidOperationException("Emplacement du programme inconnu.");
        if (IsInstalledCopy) { say("Ce programme est déjà la copie installée."); SetAutostart(InstalledAgent); return 0; }

        var current = InstalledVersion();
        var incoming = new Version(Program.Version);
        if (current is not null && current > incoming && !force)
        {
            say($"Une version plus récente est déjà installée ({current}, celle-ci : {incoming}). Rien n'est changé. Ajoutez --forcer pour revenir en arrière.");
            return 1;
        }

        StopOtherAgents(say);
        Directory.CreateDirectory(InstallDir);
        foreach (var name in new[] { AgentExe, CliExe })
        {
            var from = Path.Combine(source, name);
            if (!File.Exists(from))
            {
                if (name == AgentExe) throw new FileNotFoundException("algosafe-agent.exe introuvable à côté de ce programme.", from);
                say($"{name} absent à côté de l'agent : non installé (facultatif).");
                continue;
            }
            var to = Path.Combine(InstallDir, name);
            File.Copy(from, to, overwrite: true);
            Unblock(to);
            say($"Copié : {to}");
        }
        SetAutostart(InstalledAgent);
        say("Lancement automatique à l'ouverture de session : activé.");
        RegisterUninstall(incoming);
        say("Ajouté à « Applications installées » de Windows (désinstallation en un clic).");
        Process.Start(new ProcessStartInfo(InstalledAgent) { UseShellExecute = true });
        say($"Agent {incoming} installé et démarré (icône près de l'horloge).");
        return 0;
    }

    public static int Uninstall(AgentConfig config, Action<string> say)
    {
        StopOtherAgents(say);
        foreach (var link in config.Folders)
        {
            link.DeleteMirror();
            try { CloudFiles.SyncRoot.Unregister(Path.Combine(config.Root, link.LocalName)); say($"Dossier local détaché : {link.LocalName}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { say($"{link.LocalName} : {ex.Message}"); }
        }
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)) run?.DeleteValue(RunValue, throwOnMissingValue: false);
        say("Lancement automatique : retiré.");
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        if (!IsInstalledCopy && Directory.Exists(InstallDir))
        {
            foreach (var f in Directory.GetFiles(InstallDir))
                try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { say($"Non supprimé : {f} ({ex.Message})"); }
        }
        else if (IsInstalledCopy)
        {
            // Ce programme tourne depuis le dossier à supprimer : un processus détaché l'efface juste après sa fin.
            var script = $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; Start-Sleep -Seconds 1; " +
                         $"Remove-Item -LiteralPath '{InstallDir.Replace("'", "''")}' -Recurse -Force -ErrorAction SilentlyContinue";
            Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"{script}\"")
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            say("Programme : supprimé dès la fermeture de cette fenêtre.");
        }
        say($"Conservés : votre identité et vos clés ({AgentConfig.AppData}), la liste des dossiers (agent.json), "
            + $"les dossiers locaux ({config.Root}) et tout le partage. Réinstaller l'agent retrouve tout.");
        return 0;
    }

    /// <summary>
    /// Lancement à l'ouverture de session. Une fois l'agent installé, la copie installée reste la seule lancée,
    /// même si quelqu'un démarre un autre exemplaire (Téléchargements, clé USB).
    /// </summary>
    public static void SetAutostart(string? exe = null)
    {
        exe ??= File.Exists(InstalledAgent) ? InstalledAgent : Environment.ProcessPath;
        using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        run?.SetValue(RunValue, $"\"{exe}\"");
    }

    /// <summary>Entrée dans Paramètres, Applications installées : « Désinstaller » lance la désinstallation avec fenêtre.</summary>
    private static void RegisterUninstall(Version version)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "Algosafe");
        key.SetValue("DisplayVersion", version.ToString());
        key.SetValue("Publisher", "Algosafe (logiciel libre, EUPL 1.2)");
        key.SetValue("DisplayIcon", InstalledAgent);
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("UninstallString", $"\"{InstalledAgent}\" desinstaller --fenetre");
        key.SetValue("URLInfoAbout", "https://rodtrip2.github.io/algosafe/");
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
                "Désinstaller Algosafe de ce PC ?\n\n" +
                "Le programme, le lancement automatique et les dossiers locaux synchronisés sont retirés.\n" +
                "Restent en place : vos fichiers chiffrés sur le partage, votre identité et vos clés (pour réinstaller plus tard " +
                "sans rien perdre).\n\nLes fichiers ouverts depuis Algosafe doivent être fermés.",
                "Désinstaller Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return 1;
        var lines = new List<string>();
        try
        {
            Uninstall(config, lines.Add);
            MessageBox.Show("Algosafe est désinstallé.\n\n" + string.Join("\n", lines), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show("Désinstallation incomplète : " + ex.Message + "\n\n" + string.Join("\n", lines), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    public static Version? InstalledVersion()
    {
        if (!File.Exists(InstalledAgent)) return null;
        var v = FileVersionInfo.GetVersionInfo(InstalledAgent);
        return Version.TryParse(v.FileVersion, out var parsed) ? parsed : null;
    }

    private static void StopOtherAgents(Action<string> say)
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AgentExe)))
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try { p.Kill(); p.WaitForExit(10_000); say($"Agent en cours arrêté (processus {p.Id})."); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
    }

    /// <summary>Retire la marque « provient d'Internet » (sinon SmartScreen peut bloquer le lancement silencieux).</summary>
    private static void Unblock(string path)
    {
        try { File.Delete(path + ":Zone.Identifier"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { }
    }
}
