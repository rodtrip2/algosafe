using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Sync;

/// <summary>Ce que « Remettre le dossier à une date » ferait : versions à remettre, éléments à sortir de la corbeille.</summary>
public sealed record RollbackPlan(DateTimeOffset At, IReadOnlyList<(RemoteEntry File, FileVersion Version)> Versions,
    IReadOnlyList<TrashItem> FromTrash, int CreatedAfter, int WithoutOlderVersion);

/// <summary>
/// Remettre tout un dossier à une date (0.50.0), après un rançongiciel ou une grosse erreur : chaque fichier modifié depuis
/// reprend la version qu'il avait à cette date, et les éléments supprimés depuis sortent de la corbeille. Rien n'est
/// détruit : les versions remplacées rejoignent l'historique, les fichiers créés depuis restent en place.
/// </summary>
public static class FolderRollback
{
    public static RollbackPlan Plan(SecureFolder folder, DateTimeOffset at)
    {
        var versions = new List<(RemoteEntry, FileVersion)>();
        int createdAfter = 0, without = 0;
        foreach (var e in folder.List())
        {
            // Date d'enregistrement de la version actuelle sur le partage (le fichier .sec est écrit puis mis en place).
            var written = new DateTimeOffset(File.GetLastWriteTimeUtc(e.SecPath), TimeSpan.Zero);
            if (written <= at) continue;
            var history = folder.ListVersions(e.FileId);
            // La version en place à cette date est celle qui a été remplacée le plus tôt après elle.
            var then = history.Where(v => v.ReplacedAt > at).OrderBy(v => v.ReplacedAt).FirstOrDefault();
            if (then is not null) versions.Add((e, then));
            else if (history.Count == 0) createdAfter++;
            else without++; // versions de cette époque déjà effacées
        }
        var trash = folder.ListTrash().Where(t => t.DeletedAt > at).ToList();
        return new RollbackPlan(at, versions, trash, createdAfter, without);
    }

    /// <summary>Applique le plan. Renvoie les problèmes rencontrés (élément par élément ; le reste est fait).</summary>
    public static List<string> Apply(SecureFolder folder, RollbackPlan plan, Action<int, int>? progress = null)
    {
        var problems = new List<string>();
        int total = plan.Versions.Count + plan.FromTrash.Count, done = 0;
        // Sous-dossiers d'abord, pour que les fichiers retrouvent leur place ; parmi eux, le dernier supprimé en premier : un
        // sous-dossier supprimé avant son parent a besoin de lui pour revenir au bon endroit.
        foreach (var t in plan.FromTrash.Where(t => t.IsDirectory).OrderByDescending(t => t.DeletedAt)
                     .Concat(plan.FromTrash.Where(t => !t.IsDirectory).OrderBy(t => t.DeletedAt)))
        {
            try { folder.RestoreFromTrash(t); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException || SecureFolder.IsReadError(ex))
            { problems.Add($"{t.Name} : {ex.Message}"); }
            progress?.Invoke(++done, total);
        }
        foreach (var (file, version) in plan.Versions)
        {
            try { folder.RestoreVersion(file.FileId, version); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException || SecureFolder.IsReadError(ex))
            { problems.Add($"{file.Name} : {ex.Message}"); }
            progress?.Invoke(++done, total);
        }
        return problems;
    }

    /// <summary>Résumé du plan pour la fenêtre de confirmation.</summary>
    public static string Describe(RollbackPlan plan) =>
        T($"{plan.Versions.Count} fichier(s) reprendront leur version du {plan.At.ToLocalTime():dd/MM/yyyy HH:mm}, "
          + $"{plan.FromTrash.Count} élément(s) supprimé(s) depuis sortiront de la corbeille."
          + (plan.CreatedAfter > 0 ? $" {plan.CreatedAfter} fichier(s) créé(s) depuis restent en place." : "")
          + (plan.WithoutOlderVersion > 0 ? $" {plan.WithoutOlderVersion} fichier(s) n'ont plus de version aussi ancienne : inchangés (voir les sauvegardes)." : ""),
          $"{plan.Versions.Count} file(s) will go back to their version of {plan.At.ToLocalTime():dd/MM/yyyy HH:mm}, "
          + $"{plan.FromTrash.Count} item(s) deleted since will come out of the recycle bin."
          + (plan.CreatedAfter > 0 ? $" {plan.CreatedAfter} file(s) created since stay in place." : "")
          + (plan.WithoutOlderVersion > 0 ? $" {plan.WithoutOlderVersion} file(s) no longer have a version that old: unchanged (see the backups)." : ""));
}
