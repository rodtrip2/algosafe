using System.Diagnostics;
using Algosafe.Core;
using Algosafe.Core.Diagnostics;
using Xunit.Abstractions;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent.Tests;

/// <summary>
/// « Options pour les développeurs » : la batterie complète, lancée comme par la fenêtre des réglages, dans un vrai processus à
/// part et avec le vrai Cloud Files (CI Windows, hors domaine).
/// </summary>
[Collection(CloudFilesCollection.Name)]
public class SelfTestTests(ITestOutputHelper output)
{
    private static string Agent => Path.Combine(AppContext.BaseDirectory, "algosafe-agent.exe");

    [Fact]
    public void TheWholeBatteryPassesLeavesNothingBehindAndTouchesNoRealData()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) { output.WriteLine("Windows requis : essai ignoré."); return; }
        var results = Directory.CreateTempSubdirectory("algosafe-resultats-").FullName;
        var share = Directory.CreateTempSubdirectory("algosafe-partage-").FullName;
        var real = Snapshot(LocalData.Root);
        var launcher = new SelfTestLauncher();
        launcher.Start(share, results, Agent);
        Wait(launcher);

        Assert.Null(launcher.Error);
        var text = File.ReadAllText(launcher.ResultFile!);
        output.WriteLine(text);
        Assert.All(launcher.Results, r => Assert.True(r.Outcome == SelfTestOutcome.Ok, text));
        Assert.True(launcher.Results.Count >= 28, text);
        Assert.StartsWith(results, launcher.ResultFile);
        // Aucun nom de poste ni de compte dans un fichier fait pour être envoyé.
        Assert.DoesNotContain(Environment.MachineName, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(share, text, StringComparison.OrdinalIgnoreCase);
        // Rien ne reste : ni sur le partage choisi, ni dans le dossier temporaire, ni dans les vraies données du compte.
        Assert.Empty(Directory.GetFileSystemEntries(share));
        Assert.DoesNotContain(Directory.GetDirectories(Path.GetTempPath()), SelfTest.IsOurs);
        Assert.Equal(real, Snapshot(LocalData.Root));
    }

    [Fact]
    public void StoppingCleansUpAndStillWritesTheResults()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) { output.WriteLine("Windows requis : essai ignoré."); return; }
        var results = Directory.CreateTempSubdirectory("algosafe-resultats-").FullName;
        var launcher = new SelfTestLauncher();
        launcher.Changed += () => { if (launcher.Results.Count >= 2) launcher.Stop(); };
        launcher.Start(null, results, Agent);
        Wait(launcher);
        Assert.Null(launcher.Error);
        Assert.Contains(T("arrêté avant la fin", "stopped before the end"), File.ReadAllText(launcher.ResultFile!));
        Assert.DoesNotContain(Directory.GetDirectories(Path.GetTempPath()), SelfTest.IsOurs);
    }

    [Fact]
    public void OnlyFoldersNamedByTheBatteryAreErased()
    {
        Assert.True(SelfTest.IsOurs(Path.Combine(Path.GetTempPath(), "algosafe-essais-" + Guid.NewGuid().ToString("N"))));
        Assert.False(SelfTest.IsOurs(Path.Combine(Path.GetTempPath(), "algosafe-essais-photos")));
        Assert.False(SelfTest.IsOurs(Path.Combine(Path.GetTempPath(), "algosafe-essais-")));
    }

    private static void Wait(SelfTestLauncher launcher)
    {
        var watch = Stopwatch.StartNew();
        while (launcher.Running)
        {
            if (watch.Elapsed > TimeSpan.FromMinutes(5)) { launcher.Stop(); throw new TimeoutException("Toujours en cours : " + launcher.Current); }
            Thread.Sleep(100);
        }
    }

    private static List<string> Snapshot(string directory) => !Directory.Exists(directory) ? [] :
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(f => $"{f} {File.GetLastWriteTimeUtc(f).Ticks}").Order(StringComparer.Ordinal).ToList();
}
