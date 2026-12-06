namespace Algosafe.Agent.Tests;

/// <summary>Choix du dossier local dans l'assistant d'installation (CI Windows).</summary>
public class SetupTests
{
    [Fact]
    public void LocalFolderMustBeAnEmptyFolderOnALocalDisk()
    {
        if (!OperatingSystem.IsWindows()) return;
        var fresh = Path.Combine(Path.GetTempPath(), "algosafe-racine-" + Guid.NewGuid().ToString("N")[..8]);
        Assert.Equal(fresh.TrimEnd('\\'), SetupDialog.CheckRoot(fresh + "\\"));
        Assert.True(Directory.Exists(fresh)); // créé tout de suite : un autre compte du PC ne peut plus le prendre

        Assert.Throws<ArgumentException>(() => SetupDialog.CheckRoot(@"\\serveur\partage\Algosafe"));
        Assert.Throws<ArgumentException>(() => SetupDialog.CheckRoot(@"Algosafe"));
        Assert.Throws<ArgumentException>(() => SetupDialog.CheckRoot(Path.GetPathRoot(fresh)!));

        Directory.CreateDirectory(fresh);
        File.WriteAllText(Path.Combine(fresh, "deja.txt"), "fictif");
        Assert.Throws<ArgumentException>(() => SetupDialog.CheckRoot(fresh));
        Directory.Delete(fresh, recursive: true);
    }
}
