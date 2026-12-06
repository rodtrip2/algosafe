namespace Algosafe.Core.Keys;

/// <summary>
/// Protège un secret pour un compte du domaine (par son SID). En production : DPAPI-NG
/// (<see cref="DpapiNgProtector"/>). Pour les tests et la démonstration hors Windows :
/// <see cref="InsecureSimulationProtector"/>.
/// </summary>
public interface IMemberKeyProtector
{
    /// <summary>SID du compte qui utilise l'agent.</summary>
    string CurrentUserSid { get; }

    /// <summary>Chiffre <paramref name="secret"/> pour le seul compte <paramref name="sid"/>.</summary>
    byte[] Protect(string sid, ReadOnlySpan<byte> secret);

    /// <summary>
    /// Comme <see cref="Protect(string, ReadOnlySpan{byte})"/>, en connaissant la clé de signature du membre (celle de la
    /// liste d'accès) : une protection qui lit l'annuaire ne fait alors confiance qu'à une fiche signée par cette clé.
    /// </summary>
    byte[] Protect(string sid, ReadOnlySpan<byte> secret, byte[]? memberSigningKey) => Protect(sid, secret);

    /// <summary>
    /// Vrai si <see cref="Protect(string, ReadOnlySpan{byte}, byte[])"/> ferait aujourd'hui pour ce membre une enveloppe
    /// post-quantique (clé hybride publiée et vérifiée) : l'agent d'un administrateur s'en sert pour savoir quand
    /// renouveler la clé du dossier (<see cref="FolderKeys.UpgradeToPostQuantum"/>).
    /// </summary>
    bool ProtectsPostQuantum(string sid, byte[]? memberSigningKey) => false;

    /// <summary>Déchiffre si l'enveloppe est destinée au compte courant, sinon renvoie null.</summary>
    byte[]? TryUnprotect(byte[] blob);
}
