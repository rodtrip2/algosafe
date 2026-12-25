namespace Algosafe.Core;

/// <summary>
/// Dossier des données d'Algosafe propres à ce compte Windows sur ce poste : %LOCALAPPDATA%\Algosafe (réglages, épingles,
/// identité sans domaine, états de synchronisation). Tout le code passe par ici, pour que les essais lancés depuis
/// « Options pour les développeurs » puissent tourner sans lire ni écrire les vraies données.
/// </summary>
public static class LocalData
{
    private static string? _isolated;

    public static string Root => _isolated ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe");

    /// <summary>Vrai si ce processus travaille dans un dossier à part (essais).</summary>
    public static bool IsIsolated => _isolated is not null;

    /// <summary>
    /// Essais seulement : ce processus utilisera <paramref name="directory"/> à la place des vraies données, jusqu'à sa fin.
    /// À appeler avant tout autre usage d'Algosafe, dans un processus lancé pour cela (jamais dans l'agent).
    /// </summary>
    public static void Isolate(string directory)
    {
        if (_isolated is not null) throw new InvalidOperationException("LocalData.Isolate : déjà appelé dans ce processus.");
        var full = Path.GetFullPath(directory);
        Directory.CreateDirectory(full);
        _isolated = full;
    }
}
