using System.IO.Pipes;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Entrée « Ajouter à Algosafe » du clic droit de l'Explorateur, enregistrée pour ce seul utilisateur
/// (HKCU\Software\Classes : aucun droit administrateur). Sous Windows 11 elle figure dans « Afficher plus d'options »
/// (ou Maj + clic droit) : le menu court de Windows 11 n'accepte que les applications empaquetées (MSIX signé).
/// Le clic lance <c>algosafe-agent explorateur "&lt;dossier&gt;"</c>, qui passe le dossier à l'agent déjà lancé.
/// </summary>
internal static class ExplorerMenu
{
    public const string Command = "explorateur";
    private const string VerbName = "Algosafe.Ajouter";

    /// <summary>Entrée « Retirer le chiffrement d'Algosafe… » : dossiers seulement (et le vide d'un dossier ouvert).</summary>
    public const string RemoveCommand = "explorateur-dechiffrer";
    private const string RemoveVerbName = "Algosafe.RetirerChiffrement";

    /// <summary>Préfixe de la demande passée à l'agent lancé (« | » ne peut pas figurer dans un chemin Windows).</summary>
    public const string RemovePrefix = "dechiffrer|";

    /// <summary>
    /// Entrée « Renommer le dossier Algosafe… » (0.37.0) : Windows refuse F2 sur la racine d'un dossier Cloud Files
    /// (erreur 0x8007018B). Elle n'apparaît que sur les dossiers rangés dans le dossier local d'Algosafe (AppliesTo).
    /// </summary>
    public const string RenameCommand = "explorateur-renommer";
    private const string RenameVerbName = "Algosafe.Renommer";
    public const string RenamePrefix = "renommer|";

    /// <summary>Condition d'affichage : dossier dont le parent est le dossier local d'Algosafe.</summary>
    internal static string RenameAppliesTo(string root) => $"System.ItemFolderPathDisplay:=\"{Path.GetFullPath(root).TrimEnd('\\')}\"";

    private static readonly (string Class, string Argument)[] RemoveTargets =
    [
        (@"Directory\shell", "%1"),
        (@"Directory\Background\shell", "%V"),
    ];

    /// <summary>
    /// Clic droit sur un dossier, sur un lecteur (réseau mappé compris), et dans le vide d'un dossier ouvert (un partage
    /// ouvert compris). Jamais sur la classe NetShare (les partages listés sous \\serveur) : elle n'a pas de verbe
    /// « ouvrir » à elle, si bien que Windows prenait l'entrée d'Algosafe comme action du double-clic.
    /// </summary>
    private static readonly (string Class, string Argument)[] Targets =
    [
        (@"Directory\shell", "%1"),
        (@"Directory\Background\shell", "%V"),
        (@"Drive\shell", "%1"),
    ];

    /// <summary>Emplacements enregistrés par les versions antérieures, à retirer des postes déjà installés.</summary>
    private static readonly string[] LegacyTargets = [@"NetShare\shell"];

    public static string Label => T("Ajouter à Algosafe…", "Add to Algosafe…");
    public static string RemoveLabel => T("Retirer le chiffrement d'Algosafe…", "Remove Algosafe encryption…");
    public static string RenameLabel => T("Renommer le dossier Algosafe…", "Rename the Algosafe folder…");

    /// <summary>
    /// Crée ou met à jour l'entrée pour <paramref name="agentExe"/>. <paramref name="classesKey"/> : pour les essais.
    /// <paramref name="root"/> : dossier local d'Algosafe, pour l'entrée « Renommer » (posée au démarrage de l'agent sinon).
    /// </summary>
    public static void Register(string agentExe, string classesKey = @"Software\Classes", string? root = null)
    {
        if (root is not null)
        {
            using var rename = Registry.CurrentUser.CreateSubKey($@"{classesKey}\Directory\shell\{RenameVerbName}");
            rename.SetValue("MUIVerb", RenameLabel);
            rename.SetValue("Icon", $"\"{agentExe}\",0");
            rename.SetValue("AppliesTo", RenameAppliesTo(root));
            using var command = rename.CreateSubKey("command");
            command.SetValue("", $"\"{agentExe}\" {RenameCommand} \"%1\"");
        }
        foreach (var (cls, arg) in Targets)
        {
            using var verb = Registry.CurrentUser.CreateSubKey($@"{classesKey}\{cls}\{VerbName}");
            verb.SetValue("MUIVerb", Label);
            verb.SetValue("Icon", $"\"{agentExe}\",0");
            using var command = verb.CreateSubKey("command");
            command.SetValue("", $"\"{agentExe}\" {Command} \"{arg}\"");
        }
        foreach (var (cls, arg) in RemoveTargets)
        {
            using var verb = Registry.CurrentUser.CreateSubKey($@"{classesKey}\{cls}\{RemoveVerbName}");
            verb.SetValue("MUIVerb", RemoveLabel);
            verb.SetValue("Icon", $"\"{agentExe}\",0");
            using var command = verb.CreateSubKey("command");
            command.SetValue("", $"\"{agentExe}\" {RemoveCommand} \"{arg}\"");
        }
    }

    public static void Unregister(string classesKey = @"Software\Classes")
    {
        RemoveLegacy(classesKey);
        foreach (var (cls, _) in Targets)
            Registry.CurrentUser.DeleteSubKeyTree($@"{classesKey}\{cls}\{VerbName}", throwOnMissingSubKey: false);
        foreach (var (cls, _) in RemoveTargets)
            Registry.CurrentUser.DeleteSubKeyTree($@"{classesKey}\{cls}\{RemoveVerbName}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree($@"{classesKey}\Directory\shell\{RenameVerbName}", throwOnMissingSubKey: false);
    }

    /// <summary>La commande « Renommer » enregistrée et sa condition d'affichage (null : pas d'entrée).</summary>
    public static (string? Command, string? AppliesTo) RegisteredRename(string classesKey = @"Software\Classes")
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{classesKey}\Directory\shell\{RenameVerbName}");
        using var command = key?.OpenSubKey("command");
        return (command?.GetValue("") as string, key?.GetValue("AppliesTo") as string);
    }

    /// <summary>
    /// Retire l'entrée des classes où elle ne doit plus figurer (jusqu'à 0.36.1 : NetShare, qui détournait le
    /// double-clic sur un partage réseau). Vrai si quelque chose a été retiré.
    /// </summary>
    public static bool RemoveLegacy(string classesKey = @"Software\Classes")
    {
        var removed = false;
        foreach (var cls in LegacyTargets)
            foreach (var verb in new[] { VerbName, RemoveVerbName })
            {
                var path = $@"{classesKey}\{cls}\{verb}";
                using (var key = Registry.CurrentUser.OpenSubKey(path)) if (key is null) continue;
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
                removed = true;
            }
        return removed;
    }

    /// <summary>La commande « Retirer le chiffrement » enregistrée pour un dossier (null : pas d'entrée).</summary>
    public static string? RegisteredRemoveCommand(string classesKey = @"Software\Classes")
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{classesKey}\Directory\shell\{RemoveVerbName}\command");
        return key?.GetValue("") as string;
    }

    /// <summary>La commande enregistrée pour un dossier (null : pas d'entrée).</summary>
    public static string? RegisteredCommand(string classesKey = @"Software\Classes")
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{classesKey}\Directory\shell\{VerbName}\command");
        return key?.GetValue("") as string;
    }

    /// <summary>
    /// Au démarrage de la copie installée : l'entrée suit le programme et la langue (une mise à jour automatique remplace
    /// le programme sans repasser par l'installation).
    /// </summary>
    public static void Refresh(Action<string> log, string root)
    {
        if (!Installer.IsInstalledCopy) return;
        try
        {
            if (RemoveLegacy())
                log("Ancienne entrée du clic droit sur les partages réseau retirée (elle remplaçait l'ouverture par double-clic).");
            using (var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\Directory\shell\{VerbName}"))
            using (var remove = Registry.CurrentUser.OpenSubKey($@"Software\Classes\Directory\shell\{RemoveVerbName}"))
                if (key?.GetValue("MUIVerb") as string == Label && RegisteredCommand() == $"\"{Installer.InstalledAgent}\" {Command} \"%1\""
                    && remove?.GetValue("MUIVerb") as string == RemoveLabel && RegisteredRemoveCommand() == $"\"{Installer.InstalledAgent}\" {RemoveCommand} \"%1\""
                    && RegisteredRename() == ($"\"{Installer.InstalledAgent}\" {RenameCommand} \"%1\"", RenameAppliesTo(root))
                    && Registry.CurrentUser.OpenSubKey($@"Software\Classes\Directory\shell\{RenameVerbName}")?.GetValue("MUIVerb") as string == RenameLabel) return;
            Register(Installer.InstalledAgent, root: root);
            log("Entrées « Ajouter à Algosafe », « Retirer le chiffrement » et « Renommer le dossier Algosafe » du clic droit de l'Explorateur : enregistrées.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { log("Entrée du clic droit non enregistrée : " + ex.Message); }
    }

    // ---------- Passage du dossier à l'agent lancé ----------

    /// <summary>Canal propre à l'utilisateur et à sa session Windows.</summary>
    private static string PipeName => $"Algosafe-agent-{Environment.UserName}-{System.Diagnostics.Process.GetCurrentProcess().SessionId}";

    /// <summary>Envoie le dossier à l'agent déjà lancé. Faux si aucun agent n'écoute.</summary>
    public static bool SendToRunningAgent(string path, TimeSpan wait)
    {
        try
        {
            // CurrentUserOnly : seul un processus du même compte peut parler à l'agent (et l'agent vérifie qu'il est du même compte).
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect((int)wait.TotalMilliseconds);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(path);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Écoute les demandes du clic droit. Chaque ligne reçue est un chemin, transmis à <paramref name="onPath"/> ; rien
    /// n'est fait sans que l'utilisateur confirme dans une fenêtre.
    /// </summary>
    public static IDisposable Listen(Action<string> onPath, Action<string> log)
    {
        // Le jeton est libéré par la tâche d'écoute elle-même, une fois sortie de la boucle : l'arrêt ne fait que l'annuler,
        // et peut être appelé plusieurs fois (la fermeture de l'agent libère la zone de notification deux fois).
        var stop = new CancellationTokenSource();
        // Le canal existe dès le retour de cette méthode : la tâche d'écoute peut mettre plusieurs secondes à démarrer sur un
        // poste chargé, et un clic droit fait pendant ce temps ne trouverait aucun agent.
        NamedPipeServerStream? first = null;
        try { first = OpenPipe(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log("Canal du clic droit : " + ex.Message); }
        Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        await using var server = Interlocked.Exchange(ref first, null) ?? OpenPipe();
                        await server.WaitForConnectionAsync(stop.Token);
                        using var reader = new StreamReader(server);
                        var line = await reader.ReadLineAsync(stop.Token);
                        if (!string.IsNullOrWhiteSpace(line) && line.Length < 4096) onPath(line.Trim());
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        log("Canal du clic droit : " + ex.Message);
                        try { await Task.Delay(2000, stop.Token); } catch (OperationCanceledException) { break; }
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref first, null)?.Dispose(); // arrêté avant même d'avoir commencé
                stop.Dispose();
            }
        });
        return new Stopper(stop);
    }

    private static NamedPipeServerStream OpenPipe() =>
        new(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    /// <summary>Arrête l'écoute. Sans effet après le premier appel.</summary>
    internal sealed class Stopper(CancellationTokenSource cts) : IDisposable
    {
        private int _stopped;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }
}
