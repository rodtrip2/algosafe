namespace Algosafe.Agent.Tests;

/// <summary>Script d'installation des postes généré depuis « Gérer le parc… » (CI Windows).</summary>
public class InstallKitTests
{
    [Fact]
    public void ScriptInstallsTheAgentNextToItAndPinsTheFleet()
    {
        if (!OperatingSystem.IsWindows()) return;
        var script = InstallKitDialog.BuildScript(@"\\serveur\partage\.algosafe-parc", "ABCDEF0123456789ABCDEF0123456789",
            @"\\serveur\partage\.algosafe-services", "0011223344556677", desktop: true, "0.5.0.0", new DateTime(2026, 11, 29, 19, 0, 0), "essai");
        Assert.Contains("\"%~dp0algosafe-agent.exe\" installer --parc \"\\\\serveur\\partage\\.algosafe-parc\" --parc-empreinte ABCDEF0123456789ABCDEF0123456789"
                        + " --services \"\\\\serveur\\partage\\.algosafe-services\" --empreinte 0011223344556677 --bureau oui", script);
        Assert.Contains("if errorlevel 1 goto echec", script);
        // Empreintes lisibles dans le script : l'installation ne dépend pas du partage (0.41.0).
        Assert.Contains("ABCDEF0123456789ABCDEF0123456789\r\n", script);
        Assert.Contains("0011223344556677\r\nsetlocal", script);
        Assert.Contains("\r\n", script);

        var withoutServices = InstallKitDialog.BuildScript(@"\\s\p\.algosafe-parc", "AB", null, null, desktop: false, "0.5.0.0", DateTime.Now, "essai");
        Assert.DoesNotContain("--services", withoutServices);
        Assert.DoesNotContain("--bureau", withoutServices);
        // Un « % » dans un chemin serait lu comme une variable par cmd.
        Assert.Contains("--parc \"\\\\s\\100%% soins\\.algosafe-parc\"", InstallKitDialog.BuildScript(@"\\s\100% soins\.algosafe-parc", "AB", null, null, false, "0.5.0.0", DateTime.Now, "essai"));
    }

    [Fact]
    public void LocalPathsStayAsTheyAre()
    {
        if (!OperatingSystem.IsWindows()) return;
        var local = Path.Combine(Path.GetTempPath(), "algosafe-parc");
        Assert.Equal(Path.GetFullPath(local), InstallKitDialog.UncPath(local));
        Assert.Equal(@"\\serveur\partage\x", InstallKitDialog.UncPath(@"\\serveur\partage\x"));
    }

    [Fact]
    public void ServiceListIsLookedForNextToTheFleetSettings()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "algosafe-kit-" + Guid.NewGuid().ToString("N"));
        try
        {
            var fleet = Path.Combine(root, ".algosafe-parc");
            Directory.CreateDirectory(fleet);
            // Sans dossier relié ni réglage : à côté des réglages du parc.
            Assert.Equal(Path.Combine(root, ".algosafe-services"), InstallKitDialog.DefaultServicesPath(new AgentConfig(), fleet));
            // Emplacement réglé sur ce poste : prioritaire.
            Assert.Equal(@"\\serveur\p\.algosafe-services", InstallKitDialog.DefaultServicesPath(new AgentConfig { Services = @"\\serveur\p\.algosafe-services" }, fleet));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
