using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Épingle posée à l'installation d'un poste (réglages du parc, liste des services) même quand le partage est injoignable
/// (0.41.0) : le programme d'installation des postes contient l'empreinte COMPLÈTE de la première version, qui suffit à
/// épingler sans rien lire. Ce qui sera trouvé plus tard à cet emplacement n'est accepté que si sa première version a
/// exactement cette empreinte (même contrôle que pour une épingle posée après lecture). Une empreinte raccourcie (saisie à
/// la main) ne peut pas être épinglée ainsi : elle exige que le partage soit joignable.
/// </summary>
public static class InstallPin
{
    /// <summary>Longueur d'une empreinte complète (SHA-256 en hexadécimal).</summary>
    public const int FullLength = 64;

    public static string Normalize(string fingerprint) => fingerprint.Replace(" ", "").Replace("-", "").Trim().ToUpperInvariant();

    public enum State { Absent, Matches, Differs }

    /// <summary>
    /// Compare l'épingle du profil à l'empreinte notée à l'installation (complète ou début d'au moins 16 caractères).
    /// Les épingles sont dans le profil de l'utilisateur, où un programme lancé sous son compte peut les remplacer ;
    /// l'empreinte de l'installation pour tous les comptes est dans un dossier où seuls les administrateurs écrivent
    /// (revue du 12/12, M3).
    /// </summary>
    public static State Compare(PinStore pins, string pinName, string fingerprint)
    {
        if (pins.GetNamed(pinName) is not { } pinned) return State.Absent;
        var expected = Normalize(fingerprint);
        if (expected.Length < 16) return State.Matches; // empreinte trop courte pour conclure (refusée à l'installation de toute façon)
        return Convert.ToHexString(pinned).StartsWith(expected, StringComparison.Ordinal) ? State.Matches : State.Differs;
    }

    /// <summary>L'emplacement répond-il ? Faux s'il est absent, injoignable ou refusé.</summary>
    public static bool Reachable(Func<bool> exists)
    {
        try { return exists(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>
    /// Épingle l'empreinte complète sans lire l'emplacement. Refuse une empreinte incomplète ou différente d'une épingle
    /// déjà posée sur ce poste pour le même emplacement.
    /// </summary>
    /// <param name="what">Ce qui est épinglé, pour les messages (« les réglages du parc », « la liste des services »).</param>
    public static void PinUnread(PinStore pins, string pinName, string path, string fingerprint, string what)
    {
        var expected = Normalize(fingerprint);
        if (expected.Length != FullLength || !expected.All(Uri.IsHexDigit))
            throw new IOException(T($"Impossible de lire {what} ({path}) depuis ce poste. Sans accès au partage, l'empreinte complète ({FullLength} caractères, comme dans le programme d'installation des postes) est nécessaire.",
                                    $"Cannot read {what} ({path}) from this PC. Without access to the share, the full fingerprint ({FullLength} characters, as in the PCs' installation program) is required."));
        var hash = Convert.FromHexString(expected);
        if (pins.GetNamed(pinName) is { } already && !already.AsSpan().SequenceEqual(hash))
            throw new InvalidDataException(T($"Une autre empreinte est déjà épinglée sur ce poste pour {what} de cet emplacement.",
                                             $"Another fingerprint is already pinned on this PC for {what} at this location."));
        pins.SetNamed(pinName, hash);
    }
}
