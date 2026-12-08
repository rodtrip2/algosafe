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

    /// <summary>Crée ou met à jour l'entrée pour <paramref name="agentExe"/>. <paramref name="classesKey"/> : pour les essais.</summary>
    public static void Register(string agentExe, string classesKey = @"Software\Classes")
    {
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
    public static void Refresh(Action<string> log)
    {
        if (!Installer.IsInstalledCopy) return;
        try
        {
            if (RemoveLegacy())
                log("Ancienne entrée du clic droit sur les partages réseau retirée (elle remplaçait l'ouverture par double-clic).");
            using (var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\Directory\shell\{VerbName}"))
            using (var remove = Registry.CurrentUser.OpenSubKey($@"Software\Classes\Directory\shell\{RemoveVerbName}"))
                if (key?.GetValue("MUIVerb") as string == Label && RegisteredCommand() == $"\"{Installer.InstalledAgent}\" {Command} \"%1\""
                    && remove?.GetValue("MUIVerb") as string == RemoveLabel && RegisteredRemoveCommand() == $"\"{Installer.InstalledAgent}\" {RemoveCommand} \"%1\"") return;
            Register(Installer.InstalledAgent);
            log("Entrées « Ajouter à Algosafe » et « Retirer le chiffrement » du clic droit de l'Explorateur : enregistrées.");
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
        Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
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
            finally { stop.Dispose(); }
        });
        return new Stopper(stop);
    }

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
