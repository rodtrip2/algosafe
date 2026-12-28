using System.Security.Principal;
using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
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
            Core.Text.ProgressCopy.CopyFile(Environment.ProcessPath!, Agent, null);
        var cli = Path.Combine(source, Installer.CliExe);
        if (File.Exists(cli) && Installer.FileVersion(cli) == version && !string.Equals(Path.GetFullPath(cli), Path.Combine(Dir, Installer.CliExe), StringComparison.OrdinalIgnoreCase))
            Core.Text.ProgressCopy.CopyFile(cli, Path.Combine(Dir, Installer.CliExe), null);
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

    /// <summary>Options de l'administrateur (installation pour tous les comptes), vides sans elle.</summary>
    internal static List<string> AdminOptions()
    {
        try { return File.Exists(OptionsFile) ? Filter(File.ReadAllLines(OptionsFile).Where(l => l.Length > 0).ToArray()) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    private static string? Value(List<string> options, string name)
    {
        int i = options.IndexOf(name);
        return i >= 0 && i + 1 < options.Count ? options[i + 1] : null;
    }

    /// <summary>
    /// Revue du 12/12, M3 : les épingles (liste des services, réglages du parc) sont dans le profil de l'utilisateur, où un
    /// programme lancé sous son compte peut les remplacer. Avec l'installation pour tous les comptes, les empreintes données
    /// par l'administrateur sont dans <c>%ProgramFiles%\Algosafe</c>, où seuls les administrateurs écrivent : au démarrage
    /// puis toutes les heures, l'agent y compare ses épingles et ses emplacements, et remet ceux de l'administrateur.
    /// Renvoie les alertes à montrer (vide si tout correspond) ; les réglages modifiés sont à enregistrer par l'appelant.
    /// </summary>
    internal static List<string> CheckPins(AgentConfig c, PinStore pins, Action<string> log) => CheckPins(c, pins, AdminOptions(), log);

    internal static List<string> CheckPins(AgentConfig c, PinStore pins, List<string> options, Action<string> log)
    {
        var alerts = new List<string>();
        if (Value(options, "--services") is { } services && Value(options, "--empreinte") is { } servicesFp)
        {
            var name = Core.Services.ServiceDirectory.PinName(services);
            if (InstallPin.Compare(pins, name, servicesFp) == InstallPin.State.Differs)
            {
                alerts.Add(T("L'épingle de la liste des services a été remplacée sur ce poste : celle de l'installation est remise. Prévenez votre service informatique (programme indésirable possible).",
                             "The department list pin was replaced on this PC: the one from the installation is put back. Tell your IT department (possible unwanted program)."));
                log($"[Épingles] Liste des services : épingle différente de l'installation ({services}), remise.");
                pins.RemoveNamed(name);
                Repin(() => Core.Services.ServiceDirectory.PinAtInstall(services, pins, servicesFp), log);
            }
            // Liste déplacée avec le parc (0.54.0) : le renvoi signé par un installateur mène à l'emplacement retenu.
            if (c.Services is { } chosen && !SamePath(chosen, services) && !(FleetMove.Resolve(services, pins) is { } moved && SamePath(moved, chosen)))
            {
                alerts.Add(T("L'emplacement de la liste des services avait été changé sur ce poste : celui de l'installation est remis.",
                             "The department list location had been changed on this PC: the one from the installation is put back."));
                log($"[Épingles] Liste des services : emplacement {chosen} remplacé par celui de l'installation ({services}).");
                c.Services = services;
            }
        }
        if (Value(options, "--parc") is { } fleet && Value(options, "--parc-empreinte") is { } fleetFp)
        {
            var name = FleetDirectory.PinName(fleet);
            if (InstallPin.Compare(pins, name, fleetFp) == InstallPin.State.Differs)
            {
                alerts.Add(T("L'épingle des réglages du parc a été remplacée sur ce poste : celle de l'installation est remise. Prévenez votre service informatique (programme indésirable possible).",
                             "The fleet settings pin was replaced on this PC: the one from the installation is put back. Tell your IT department (possible unwanted program)."));
                log($"[Épingles] Réglages du parc : épingle différente de l'installation ({fleet}), remise.");
                pins.RemoveNamed(name);
                Repin(() => FleetDirectory.PinAtInstall(fleet, pins, fleetFp), log);
            }
            // Un autre emplacement n'est accepté que s'il est atteint par les rattachements signés du parc de l'installation.
            if (c.Fleet is { } chosen && !SamePath(chosen, fleet) && LeadsElsewhere(fleet, chosen, pins) == true)
            {
                alerts.Add(T("L'emplacement des réglages du parc avait été changé sur ce poste : celui de l'installation est remis.",
                             "The fleet settings location had been changed on this PC: the one from the installation is put back."));
                log($"[Épingles] Réglages du parc : emplacement {chosen} remplacé par celui de l'installation ({fleet}).");
                c.Fleet = fleet;
            }
        }
        return alerts;
    }

    /// <summary>Vrai si le parc de l'installation ne mène pas à <paramref name="chosen"/> ; null si on ne peut pas le savoir (partage injoignable).</summary>
    private static bool? LeadsElsewhere(string installed, string chosen, PinStore pins)
    {
        try
        {
            if (FleetDirectory.LoadPinned(installed, pins) is not { } d) return null;
            var end = d.FollowMerges(pins);
            return !SamePath(end.Path, chosen);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException
                                       or System.Security.Cryptography.CryptographicException or ArgumentException) { return null; }
    }

    private static void Repin(Action pin, Action<string> log)
    {
        try { pin(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or System.Text.Json.JsonException)
        { log("[Épingles] Épingle de l'installation pas encore remise : " + e.Message); }
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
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
