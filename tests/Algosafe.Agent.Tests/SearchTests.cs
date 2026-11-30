namespace Algosafe.Agent.Tests;

/// <summary>Recherche par nom dans les dossiers du poste.</summary>
public class SearchTests
{
    [Fact]
    public void NamesAreFoundWithoutCaseOrAccentsInSubfolders()
    {
        var root = Path.Combine(Path.GetTempPath(), "algosafe-recherche-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "Réunions", "2026"));
        try
        {
            File.WriteAllText(Path.Combine(root, "Planning été.xlsx"), "");
            File.WriteAllText(Path.Combine(root, "Réunions", "2026", "Compte rendu réunion.docx"), "");
            File.WriteAllText(Path.Combine(root, "Autre.txt"), "");
            var roots = new[] { (Folder: "Service", Root: root) };

            var hits = NameSearch.Find(roots, "reunion").ToList();
            Assert.Equal(2, hits.Count); // le sous-dossier « Réunions » et le compte rendu
            Assert.Contains(hits, h => h.IsDirectory && h.Relative == "Réunions");
            Assert.Contains(hits, h => !h.IsDirectory && h.Relative == Path.Combine("Réunions", "2026", "Compte rendu réunion.docx"));

            Assert.Equal("Planning été.xlsx", Path.GetFileName(Assert.Single(NameSearch.Find(roots, "PLANNING ete")).Path));
            Assert.Empty(NameSearch.Find(roots, "planning hiver"));
            Assert.Empty(NameSearch.Find(roots, "   "));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
