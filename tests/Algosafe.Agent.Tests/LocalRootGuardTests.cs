using Algosafe.Agent;

namespace Algosafe.Agent.Tests;

/// <summary>Garde-fou du dossier local quand plusieurs comptes Windows partagent le PC (CI Windows).</summary>
public class LocalRootGuardTests : IDisposable
{
    private const string Me = "S-1-5-21-1-2-3-1001", Bob = "S-1-5-21-1-2-3-1002";
    private readonly string _dir = Directory.CreateTempSubdirectory("algosafe-racine-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string? Check(string root, string? owner = Me, FileAttributes attributes = FileAttributes.Directory) =>
        LocalRootGuard.Problem(root, Me, Path.Combine(_dir, "Users", "moi"), _ => owner, _ => attributes);

    [Fact]
    public void MyOwnFolderIsAccepted()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateDirectory(Path.Combine(_dir, "Users", "moi", "Algosafe")).FullName;
        Assert.Null(Check(root));
        Assert.Null(Check(Path.Combine(_dir, "D", "Algosafe-moi"))); // pas encore créé
        Assert.Null(Check(root, owner: "S-1-5-32-544")); // créé par un administrateur pour moi
    }

    [Fact]
    public void AnotherAccountsProfileOrFolderIsRefused()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.NotNull(Check(Path.Combine(_dir, "Users", "bob", "Algosafe")));
        var shared = Directory.CreateDirectory(Path.Combine(_dir, "D", "Algosafe")).FullName;
        Assert.NotNull(Check(shared, owner: Bob));
    }

    [Fact]
    public void AFolderInsideASyncedFolderOrALinkIsRefused()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateDirectory(Path.Combine(_dir, "OneDrive", "Algosafe")).FullName;
        Assert.NotNull(Check(root, attributes: FileAttributes.Directory | FileAttributes.ReparsePoint));
    }
}
