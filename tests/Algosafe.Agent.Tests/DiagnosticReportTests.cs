using System.IO.Compression;
using Algosafe.Core.Sync;

namespace Algosafe.Agent.Tests;

/// <summary>Rapport de diagnostic : rien d'identifiant ne sort du poste (CI Windows).</summary>
public class DiagnosticReportTests
{
    [Fact]
    public void ReportMasksNamesOfLinkedAndRemovedFolders()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tmp = Path.Combine(Path.GetTempPath(), "algosafe-rapport-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        var linkedId = Guid.NewGuid();
        var removedId = Guid.NewGuid();
        var etat = Path.Combine(AgentConfig.AppData, "etat");
        Directory.CreateDirectory(etat);
        Save(Path.Combine(etat, linkedId + ".json"), ("Bilan fictif.docx", Guid.NewGuid()), ("Equipe/Planning fictif.xlsx", Guid.NewGuid()));
        Save(Path.Combine(etat, removedId + ".json"), ("Ancien fictif.txt", Guid.NewGuid()));
        try
        {
            var config = new AgentConfig { LocalRoot = Path.Combine(tmp, "local") };
            config.Folders.Add(new FolderLink(@"\\srv-fictif\partage\Service fictif", "Service fictif") { FolderId = linkedId });
            var log = Path.Combine(tmp, "agent.log");
            File.WriteAllLines(log, [
                @"2026-11-27 10:00:00 [Service fictif] Uploaded : Equipe/Planning fictif.xlsx — nouveau",
                @"2026-11-27 10:00:01 [Service fictif] Ouverture de Bilan fictif.docx par WINWORD.EXE",
                @"2026-11-27 10:00:02 [Dossier retire fictif] DeletedLocal : Ancien fictif.txt",
                @"2026-11-27 10:00:03 Partage \\srv-fictif\partage\.algosafe-services lu",
                "2026-11-27 10:00:04 Membre S-1-5-21-111-222-333-1105 ajouté",
            ]);

            var zip = DiagnosticReport.Create(config, log, tmp);
            using var archive = ZipFile.OpenRead(zip);
            using var reader = new StreamReader(archive.GetEntry("rapport.txt")!.Open());
            var text = reader.ReadToEnd();

            foreach (var secret in new[] { "Bilan", "Planning", "Equipe", "Ancien", "Service fictif", "Dossier retire", "srv-fictif", "111-222-333", Environment.MachineName })
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[dossier retiré] DeletedLocal : [fichier", text);
            Assert.Contains("WINWORD.EXE", text);
            Assert.Contains(@"\\[serveur]\partage\.algosafe-services", text);
        }
        finally
        {
            File.Delete(Path.Combine(etat, linkedId + ".json"));
            File.Delete(Path.Combine(etat, removedId + ".json"));
        }
    }

    private static void Save(string path, params (string Name, Guid Id)[] files)
    {
        var state = new SyncState();
        foreach (var (name, id) in files)
        {
            state.Items[id] = new SyncItem { FileId = id, Name = name, BaseTag = "x" };
            if (name.Contains('/')) { var d = Guid.NewGuid(); state.Directories[d] = new SyncDirectory { DirId = d, Path = name[..name.LastIndexOf('/')], BaseTag = "x" }; }
        }
        state.Save(path);
    }
}
