using System.IO.Compression;
using System.Text;
using Algosafe.Core.Diagnostics;
using Algosafe.Core.Sync;

namespace Algosafe.Agent;

/// <summary>
/// Rapport à envoyer quand quelque chose ne va pas : version, état de chaque dossier et fin du journal,
/// avec noms de fichiers, de dossiers, chemins du partage, nom du poste et de l'utilisateur, SID et codes masqués.
/// Aucun contenu de fichier, aucune clé. Le fichier texte est lisible avant envoi.
/// </summary>
internal static class DiagnosticReport
{
    public const int LogLines = 3000;

    public static string Create(AgentConfig config, string logPath, string? outputDir = null)
    {
        var masker = new ReportMasker();
        masker.AddSecret(Environment.MachineName, "[poste]");
        masker.AddSecret(Environment.UserName, "[utilisateur]");
        masker.AddSecret(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "[profil]");
        if (Environment.UserDomainName != Environment.MachineName) masker.AddSecret(Environment.UserDomainName, "[domaine]");

        var states = new List<(FolderLink Link, SyncState? State)>();
        foreach (var link in config.Folders)
        {
            masker.AddFolder(link.LocalName, link.SharePath, Path.Combine(config.Root, link.LocalName));
            SyncState? state = null;
            if (link.FolderId is { } id)
            {
                var path = Path.Combine(AgentConfig.AppData, "etat", id + ".json");
                try { if (File.Exists(path)) state = SyncState.Load(path); } catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
            }
            if (state is not null)
            {
                foreach (var d in state.Directories.Values) masker.AddDirectory(d.Path);
                foreach (var i in state.Items.Values) masker.AddFile(i.Name);
            }
            states.Add((link, state));
        }

        // États des dossiers retirés de ce poste : leurs noms figurent encore dans le journal.
        var etat = Path.Combine(AgentConfig.AppData, "etat");
        var linked = config.Folders.Select(f => f.FolderId).Where(i => i is not null).Select(i => i!.Value + ".json").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(etat))
            foreach (var f in Directory.GetFiles(etat, "*.json").Where(f => Guid.TryParse(Path.GetFileNameWithoutExtension(f), out _) && !linked.Contains(Path.GetFileName(f))))
            {
                try
                {
                    var old = SyncState.Load(f);
                    foreach (var d in old.Directories.Values) masker.AddDirectory(d.Path);
                    foreach (var i in old.Items.Values) masker.AddFile(i.Name);
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
            }

        var text = new StringBuilder();
        text.AppendLine($"Rapport de diagnostic Algosafe, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"Agent {Program.Version}, {Environment.ProcessPath}");
        text.AppendLine($"Windows {Environment.OSVersion.Version}, {(Environment.Is64BitOperatingSystem ? "64" : "32")} bits, .NET {Environment.Version}");
        text.AppendLine($"Installé : {(Installer.IsInstalledCopy ? "oui (copie installée)" : Installer.InstalledVersion() is { } v ? $"version {v} dans le profil, autre exemplaire lancé" : "non")}");
        text.AppendLine($"Sauvegarde : {(config.Backup is null ? "aucune" : "configurée")} ; mises à jour : {(config.Updates is null ? "emplacement par défaut" : "emplacement réglé")}");
        text.AppendLine();
        foreach (var (link, state) in states)
        {
            text.AppendLine($"Dossier {link.LocalName}");
            text.AppendLine($"  partage {link.SharePath} ; hors ligne {(link.Offline ? "oui" : "non")}, durée {link.OfflineLabel}, mode parano {(link.Paranoid ? "oui" : "non")}");
            if (state is null) { text.AppendLine("  pas encore d'état local"); continue; }
            text.AppendLine($"  {state.Items.Count} fichier(s), {state.Directories.Count} sous-dossier(s), {state.Items.Values.Count(i => i.HydratedAt is not null)} déchiffré(s) sur le poste");
            text.AppendLine($"  dernier contact avec le partage : {(state.LastOnline is { } t ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "jamais")}");
        }
        text.AppendLine();
        text.AppendLine($"--- {LogLines} dernières lignes du journal ---");
        foreach (var line in Tail(logPath, LogLines)) text.AppendLine(line);

        var masked = masker.Mask(text.ToString());
        // Lignes « [nom du dossier] … » d'un dossier qui n'est plus relié (son nom n'est plus connu).
        masked = System.Text.RegularExpressions.Regex.Replace(masked,
            @"(?m)^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d )\[(?!\[)[^\]\r\n]+\]", "$1[dossier retiré]");
        outputDir ??= Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        Directory.CreateDirectory(outputDir);
        var zip = Path.Combine(outputDir, $"algosafe-rapport-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("rapport.txt");
            using var w = new StreamWriter(entry.Open(), new UTF8Encoding(true));
            w.Write(masked);
        }
        return zip;
    }

    private static IEnumerable<string> Tail(string path, int count)
    {
        var lines = new Queue<string>();
        foreach (var p in new[] { path + ".1", path })
        {
            if (!File.Exists(p)) continue;
            using var s = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(s, Encoding.UTF8);
            while (r.ReadLine() is { } line) { lines.Enqueue(line); if (lines.Count > count) lines.Dequeue(); }
        }
        return lines;
    }
}
