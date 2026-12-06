using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Signing;

namespace Algosafe.Tests;

/// <summary>Un utilisateur simulé : son SID, sa « session » DPAPI-NG simulée et sa clé de signature.</summary>
public sealed class User(string sid) : IDisposable
{
    public string Sid { get; } = sid;
    public IMemberKeyProtector Protector { get; } = new InsecureSimulationProtector(sid);
    public SigningKey Key { get; } = TestData.Hybrid ? SigningKey.GenerateHybrid() : SigningKey.Generate();
    public void Dispose() => Key.Dispose();
}

public static class TestData
{
    public static readonly Argon2Parameters FastArgon = new(1024, 1, 1);

    /// <summary>
    /// ALGOSAFE_ESSAIS_HYBRIDES=1 : les utilisateurs simulés ont des clés de signature hybrides (post-quantiques) ; la CI
    /// passe toute la suite une fois de chaque façon.
    /// </summary>
    public static bool Hybrid { get; } = Environment.GetEnvironmentVariable("ALGOSAFE_ESSAIS_HYBRIDES") == "1";

    // Lazy : les tests tournent en parallèle, deux générations simultanées donnaient deux clés différentes (essai instable).
    private static readonly Lazy<(RecoveryPublicKey, RecoveryPrivateFile, string)> _recovery =
        new(() => RecoveryKeys.Generate("Responsable de service", FastArgon, Hybrid), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Clé de récupération partagée par les tests (la génération RSA 3072 est lente).</summary>
    public static (RecoveryPublicKey Public, RecoveryPrivateFile Private, string Code) Recovery => _recovery.Value;

    public static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "algosafe-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }
}

internal static class TestLanguage
{
    /// <summary>Les tests vérifient les messages en français, quelle que soit la langue de la machine de CI.</summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void French()
    {
        Algosafe.Core.Text.Lang.Set(false);
        // Réglage du parc « postQuantum » simulé : indépendant du poste qui lance les essais.
        PostQuantumPolicy.Source = () => TestData.Hybrid;
    }
}
