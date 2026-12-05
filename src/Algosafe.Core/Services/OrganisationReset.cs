using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Services;

/// <summary>
/// Repartir de zéro dans la configuration (0.21.0) sans rien détruire : la liste des services et les réglages du parc du
/// partage sont mis de côté (renommés et datés), et la mémoire de ce poste (épingles, dernières versions vues, copies) est
/// rangée dans un dossier daté des épingles. Renommer le dossier mis de côté, ou remettre les épingles rangées, annule tout.
/// </summary>
public static class OrganisationReset
{
    public const string AsideMarker = ".mis-de-cote-";

    /// <summary>Nom daté donné à un dossier mis de côté (« .algosafe-services.mis-de-cote-20261205-162700 »).</summary>
    public static string AsideName(string dir, DateTime now) =>
        Path.GetFileName(Path.GetFullPath(dir).TrimEnd('\\', '/')) + AsideMarker + now.ToString("yyyyMMdd-HHmmss");

    /// <summary>
    /// Met de côté un dossier technique du partage (liste des services, réglages du parc) : il est renommé, plus aucun poste
    /// ne le trouve, et son contenu reste intact. Renvoie le nouvel emplacement, ou null s'il n'existait pas.
    /// </summary>
    public static string? SetAside(string dir, DateTime now)
    {
        var full = Path.GetFullPath(dir).TrimEnd('\\', '/');
        if (!Directory.Exists(full)) return null;
        var target = Path.Combine(Path.GetDirectoryName(full)!, AsideName(full, now));
        if (Directory.Exists(target)) throw new IOException(T("Un dossier mis de côté porte déjà ce nom : réessayez dans une seconde.", "A set-aside folder already has this name: try again in a second."));
        Directory.Move(full, target);
        return target;
    }

    /// <summary>
    /// Range la mémoire de ce poste sur les listes des services et les réglages du parc (épingles, dernières versions vues,
    /// copies) dans <c>reinitialisation-&lt;date&gt;</c>, avec les épingles : le poste ne reconnaît plus aucune liste ni aucun
    /// parc, et demandera de nouveau leur empreinte. Les épingles des dossiers et de votre identité ne bougent pas.
    /// Renvoie le dossier de rangement (null si rien à ranger).
    /// </summary>
    public static string? ArchivePins(PinStore pins, DateTime now)
    {
        var entries = new[] { "services-*", "parc-*" }
            .SelectMany(p => pins.Find(p).Concat(pins.FindDirectories(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (entries.Count == 0) return null;
        var archive = pins.PathOf("reinitialisation-" + now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(archive);
        foreach (var e in entries)
        {
            var to = Path.Combine(archive, Path.GetFileName(e));
            if (Directory.Exists(e)) Directory.Move(e, to); else File.Move(e, to);
        }
        return archive;
    }
}
