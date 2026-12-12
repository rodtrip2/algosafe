namespace Algosafe.Core.Keys;

/// <summary>
/// Les nouvelles clés (signature d'un compte, identité sans domaine, clé de récupération, code personnel) sont-elles
/// hybrides post-quantiques ? Oui quand les réglages du parc l'imposent (« postQuantum »), ou, sur un poste qui ne suit aucun
/// parc, sauf si la personne l'a coupée (0.47.0, l'agent l'inscrit dans le cache des réglages). Les clés existantes ne changent
/// pas ici. Dans un parc qui ne l'impose pas, les clés restent classiques : un agent antérieur à 0.31.0 ne saurait pas lire les nouvelles.
/// </summary>
public static class PostQuantumPolicy
{
    /// <summary>Source du réglage (remplaçable dans les essais).</summary>
    public static Func<bool> Source { get; set; } = () => Fleet.FleetCache.Read().PostQuantum == true;

    public static bool NewKeysHybrid => Source();
}
