using Algosafe.Core.Signing;

namespace Algosafe.Core.Keys;

/// <summary>
/// Empreintes déjà vérifiées de vive voix par le compte courant, gardées sur ce poste (dans ses épingles) : on ne
/// redemande pas le code d'une personne dont la clé de l'annuaire est celle vérifiée la dernière fois. Une clé changée
/// (fiche recréée, autre poste sans domaine, clé glissée dans l'annuaire) ne correspond plus : le code est redemandé.
/// Rien n'est écrit sur le partage, aucun format ne change.
/// </summary>
public sealed class VerifiedPeople(PinStore pins)
{
    public static VerifiedPeople Default() => new(PinStore.Default());

    private static string Name(string sid)
    {
        if (sid.Length is 0 or > 200 || sid.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-')))
            throw new ArgumentException(Text.Lang.T("Identifiant invalide.", "Invalid identifier."), nameof(sid));
        return "verifie-" + sid;
    }

    /// <summary>La clé <paramref name="publicKey"/> de <paramref name="sid"/> a-t-elle déjà été vérifiée par ce compte ?</summary>
    public bool IsVerified(string sid, byte[]? publicKey)
    {
        if (publicKey is null) return false;
        try { return pins.GetNamed(Name(sid)) is { } known && known.AsSpan().SequenceEqual(SigningPublicKey.FingerprintOf(publicKey)); }
        catch (Exception e) when (e is ArgumentException or FormatException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Retient la clé vérifiée (après un code lu de vive voix ou une invitation acceptée avec son code).</summary>
    public void Remember(string sid, byte[] publicKey) => pins.SetNamed(Name(sid), SigningPublicKey.FingerprintOf(publicKey));
}
