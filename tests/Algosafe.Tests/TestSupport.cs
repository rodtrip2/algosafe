using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Signing;

namespace Algosafe.Tests;

/// <summary>Un utilisateur simulé : son SID, sa « session » DPAPI-NG simulée et sa clé de signature.</summary>
public sealed class User(string sid) : IDisposable
{
    public string Sid { get; } = sid;
    public IMemberKeyProtector Protector { get; } = new InsecureSimulationProtector(sid);
    public SigningKey Key { get; } = SigningKey.Generate();
    public void Dispose() => Key.Dispose();
}

public static class TestData
{
    public static readonly Argon2Parameters FastArgon = new(1024, 1, 1);

    private static (RecoveryPublicKey, RecoveryPrivateFile, string)? _recovery;

    /// <summary>Clé de récupération partagée par les tests (la génération RSA 3072 est lente).</summary>
    public static (RecoveryPublicKey Public, RecoveryPrivateFile Private, string Code) Recovery =>
        _recovery ??= RecoveryKeys.Generate("Cadre de santé", FastArgon);

    public static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "algosafe-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }
}
