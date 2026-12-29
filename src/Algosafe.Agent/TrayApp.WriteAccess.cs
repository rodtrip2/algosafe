using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

// Contrôle des droits avant de chiffrer des fichiers en clair (0.57.0).
internal sealed partial class TrayApp
{
    /// <summary>
    /// Vérifie les droits sur chaque élément avant toute modification et, s'il en manque, demande quoi faire. Après une
    /// modification des droits, tout est vérifié de nouveau. Renvoie les éléments à laisser en clair (chemins relatifs), vide
    /// si tout est en ordre, ou null si l'opération est annulée.
    /// </summary>
    /// <param name="items">Éléments à contrôler, appelé hors du fil de l'interface ; vrai après une modification des droits ; la fenêtre montre leur recherche.</param>
    private HashSet<string>? CheckWriteAccess(string name, Func<bool, WorkProgressForm, IReadOnlyList<AccessItem>> items)
    {
        var access = new WindowsAccess();
        var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (bool again = false; ; again = true)
        {
            List<AccessIssue> issues;
            try
            {
                issues = WorkProgressForm.Run(null, T($"Vérification des droits sur « {name} »", $"Checking the rights on \"{name}\""),
                    T("Algosafe vérifie qu'il pourra remplacer chaque fichier par sa version chiffrée. Rien n'est modifié.", "Algosafe checks that it can replace each file with its encrypted version. Nothing is changed."),
                    f => WriteCheck.Run(items(again, f), access, refused, f.Display, f.Token), canStop: true, quick: true);
            }
            catch (OperationCanceledException) { return null; }
            if (issues.Count == 0) return new HashSet<string>();
            _log($"Droits insuffisants avant chiffrement : {issues.Count} élément(s), dont {issues.Count(i => i.CanFix)} modifiable(s) par ce compte.");
            foreach (var i in issues.Take(20)) _log($"Droits insuffisants : {FolderAgent.Names.Of(i.Item.PhysicalPath)} ({i.Item.Kind})");

            using var dialog = new WriteAccessDialog(name, issues);
            dialog.ShowDialog();
            if (dialog.Choice == WriteAccessChoice.Cancel) return null;
            if (dialog.Choice == WriteAccessChoice.Skip) return issues.Select(i => i.Item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var fixable = issues.Where(i => i.CanFix).Select(i => i.Item).ToList();
            int changed = WorkProgressForm.Run(null, T($"Modification des droits sur « {name} »", $"Changing the rights on \"{name}\""), null, f =>
            {
                int n = 0;
                var counter = new Core.Text.ProgressCounter(f.Display, fixable.Count, fixable.Count);
                for (int i = 0; i < fixable.Count && !f.Stopped; i++)
                {
                    counter.Begin(i, fixable[i].Name, 0, 1);
                    if (access.Grant(fixable[i], _log)) n++; else refused.Add(fixable[i].PhysicalPath);
                    counter.End();
                }
                return n;
            }, canStop: true);
            _log($"Droits modifiés pour ce compte sur {changed} élément(s), {fixable.Count - changed} non modifié(s).");
        }
    }
}
