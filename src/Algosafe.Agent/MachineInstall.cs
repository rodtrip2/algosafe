using System.Security.Principal;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Installation facultative pour tous les comptes du PC (0.32.0), par un administrateur :
/// <c>algosafe-agent installer --tous-les-comptes [options]</c> copie le programme dans <c>%ProgramFiles%\Algosafe</c> et
/// ajoute une entrée HKLM\...\Run. À l'ouverture de session de chaque compte, cette copie installe Algosafe pour ce compte
/// (dans son profil, avec les options de l'administrateur : liste des services, parc…) puis s'efface derrière la copie du
/// compte : chacun garde ses réglages, ses dossiers et ses mises à jour automatiques, sans droit administrateur.
/// Un compte qui désinstalle Algosafe n'est plus réinstallé à chaque session.
/// </summary>
internal static class MachineInstall
{
    /// <summary>Argument de l'entrée HKLM\...\Run.</summary>
    public const string SessionArgument = "session-tous-les-comptes";
    public const string Option = "--tous-les-comptes";
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", RunValue = "Algosafe";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Algosafe-tous-les-comptes";
    private const string UserKey = @"Software\Algosafe", RefusedValue = "RefusTousLesComptes";
    /// <summary>Options reprises pour chaque compte (avec leur valeur), les seules acceptées dans le fichier des options.</summary>
    private static readonly string[] KeptOptions = ["--services", "--empreinte", "--parc", "--parc-empreinte", "--sans-domaine", "--demarrage-auto", "--bureau"];

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Algosafe");
    public static string Agent => Path.Combine(Dir, Installer.AgentExe);
    /// <summary>Options de l'administrateur, une par ligne (dossier protégé : seuls les administrateurs y écrivent).</summary>
    private static string OptionsFile => Path.Combine(Dir, "options-installation.txt");

    public static bool Installed => File.Exists(Agent);
    private static bool IsAdmin => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>Options gardées pour chaque compte (les autres sont refusées).</summary>
    internal static List<string> Filter(string[] args)
    {
        var kept = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "installer" or Option or "--forcer") continue;
            if (args[i] == "--dossier-local")
                throw new ArgumentException(T("--dossier-local ne va pas avec --tous-les-comptes : chaque compte a son propre dossier local, dans son profil.",
                                              "--dossier-local does not go with --tous-les-comptes: each account has its own local folder, in its profile."));
            if (!KeptOptions.Contains(args[i]) || i + 1 >= args.Length)
                throw new ArgumentException(T($"Option inconnue avec --tous-les-comptes : {args[i]}", $"Unknown option with --tous-les-comptes: {args[i]}"));
            var value = args[++i];
            if (value.Contains('\n') || value.Contains('\r')) throw new ArgumentException(T("Valeur d'option invalide.", "Invalid option value."));
            kept.Add(args[i - 1]);
            kept.Add(value);
        }
        return kept;
    }

    public static int Install(string[] args, Action<string> say)
    {
        var options = Filter(args);
        if (!IsAdmin)
            throw new UnauthorizedAccessException(T("Installation pour tous les comptes : il faut les droits d'administrateur (invite de commandes « Exécuter en tant qu'administrateur »).",
                                                    "Installation for all accounts: administrator rights are needed (command prompt \"Run as administrator\")."));
        Directory.CreateDirectory(Dir);
        var source = Path.GetDirectoryName(Environment.ProcessPath)!;
        var version = new Version(Program.Version);
        if (!string.Equals(Path.GetFullPath(Environment.ProcessPath!), Path.GetFullPath(Agent), StringComparison.OrdinalIgnoreCase))
            File.Copy(Environment.ProcessPath!, Agent, overwrite: true);
        var cli = Path.Combine(source, Installer.CliExe);
        if (File.Exists(cli) && Installer.FileVersion(cli) == version && !string.Equals(Path.GetFullPath(cli), Path.Combine(Dir, Installer.CliExe), StringComparison.OrdinalIgnoreCase))
            File.Copy(cli, Path.Combine(Dir, Installer.CliExe), overwrite: true);
        File.WriteAllLines(OptionsFile, options);
        say(T($"Programme copié pour tous les comptes : {Dir}", $"Program copied for all accounts: {Dir}"));
        using (var run = Registry.LocalMachine.CreateSubKey(RunKey)) run.SetValue(RunValue, $"\"{Agent}\" {SessionArgument}");
        using (var key = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", T("Algosafe (tous les comptes)", "Algosafe (all accounts)"));
            key.SetValue("DisplayVersion", version.ToString());
            key.SetValue("Publisher", "Algosafe");
            key.SetValue("DisplayIcon", Agent);
            key.SetValue("InstallLocation", Dir);
            key.SetValue("UninstallString", $"\"{Agent}\" desinstaller {Option}");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        say(T("Chaque compte recevra Algosafe à sa prochaine ouverture de session (installé dans son profil, mises à jour automatiques comprises).",
              "Each account will get Algosafe at its next sign-in (installed in its profile, automatic updates included)."));
        if (options.Count > 0) say(T($"Options reprises pour chaque compte : {string.Join(' ', options)}", $"Options applied for each account: {string.Join(' ', options)}"));
        return 0;
    }

    public static int Uninstall(Action<string> say)
    {
        if (!IsAdmin)
            throw new UnauthorizedAccessException(T("Il faut les droits d'administrateur pour retirer l'installation pour tous les comptes.",
                                                    "Administrator rights are needed to remove the installation for all accounts."));
        using (var run = Registry.LocalMachine.OpenSubKey(RunKey, writable: true)) run?.DeleteValue(RunValue, throwOnMissingValue: false);
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        foreach (var f in Directory.Exists(Dir) ? Directory.GetFiles(Dir) : [])
            try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { say(T($"Non supprimé : {f} ({ex.Message})", $"Not deleted: {f} ({ex.Message})")); }
        try { if (Directory.Exists(Dir) && !Directory.EnumerateFileSystemEntries(Dir).Any()) Directory.Delete(Dir); } catch (IOException) { }
        say(T("Installation pour tous les comptes retirée. Les comptes qui ont déjà Algosafe le gardent (chacun peut le désinstaller).",
              "Installation for all accounts removed. Accounts that already have Algosafe keep it (each can uninstall it)."));
        return 0;
    }

    /// <summary>
    /// Ouverture de session (HKLM\...\Run) : installe Algosafe pour ce compte s'il ne l'a pas encore, ne l'a pas refusé et
    /// que le lancement automatique n'est pas coupé par l'organisation ou le parc. Sinon, rien.
    /// </summary>
    public static int Session(Func<string[], int> runCommand, Action<string> log)
    {
        if (File.Exists(Installer.InstalledAgent)) return 0; // déjà installé pour ce compte : sa propre entrée le lance (ou il l'a coupée)
        if (Refused) { log("Installation pour tous les comptes : ce compte a désinstallé Algosafe, rien n'est fait."); return 0; }
        if (!Startup.AutoStartEnabled) { log("Installation pour tous les comptes : lancement automatique coupé, rien n'est fait."); return 0; }
        var options = File.Exists(OptionsFile) ? Filter(File.ReadAllLines(OptionsFile).Where(l => l.Length > 0).ToArray()) : [];
        log($"Installation pour tous les comptes : installation pour ce compte ({string.Join(' ', options)}).");
        return runCommand(["installer", .. options]);
    }

    /// <summary>Ce compte a désinstallé Algosafe alors qu'il était installé pour tous les comptes.</summary>
    public static bool Refused
    {
        get
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(UserKey); return k?.GetValue(RefusedValue) is int v && v == 1; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(UserKey);
            if (value) k.SetValue(RefusedValue, 1, RegistryValueKind.DWord); else k.DeleteValue(RefusedValue, throwOnMissingValue: false);
        }
    }
}
