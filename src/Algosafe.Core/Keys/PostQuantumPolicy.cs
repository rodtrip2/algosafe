namespace Algosafe.Core.Keys;

/// <summary>
/// Les nouvelles clés (signature d'un compte, identité sans domaine, clé de récupération, code personnel) sont-elles
/// hybrides post-quantiques ? Oui quand les réglages du parc l'imposent (« postQuantum »). Les clés existantes ne changent
/// pas ici. Tant que le parc ne l'impose pas, les clés restent classiques : un agent plus ancien du même partage ne
/// saurait pas lire les nouvelles.
/// </summary>
public static class PostQuantumPolicy
{
    /// <summary>Source du réglage (remplaçable dans les essais).</summary>
    public static Func<bool> Source { get; set; } = () => Fleet.FleetCache.Read().PostQuantum == true;

    public static bool NewKeysHybrid => Source();
}
