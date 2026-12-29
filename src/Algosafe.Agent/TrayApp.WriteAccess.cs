using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

// Contrôle des droits (0.57.0) et des fichiers ouverts (0.58.0) avant de chiffrer des fichiers en clair.
internal sealed partial class TrayApp
{
    /// <summary>
    /// Vérifie avant toute modification que chaque élément a les droits nécessaires et n'est pas ouvert par un programme ;
    /// sinon, demande quoi faire. Après une modification des droits ou un « Réessayer », tout est vérifié de nouveau. Renvoie les éléments à laisser en clair (chemins relatifs), vide
    /// si tout est en ordre, ou null si l'opération est annulée.
    /// </summary>
    /// <param name="items">Éléments à contrôler, appelé hors du fil de l'interface ; vrai à partir de la deuxième vérification ; la fenêtre montre leur recherche.</param>
    private HashSet<string>? CheckWriteAccess(string name, Func<bool, WorkProgressForm, IReadOnlyList<AccessItem>> items)
    {
        var access = new WindowsAccess();
        var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // déjà laissés en clair : plus rien à demander
        for (bool again = false; ; again = true)
        {
            AccessReport report;
            try
            {
                report = WorkProgressForm.Run(null, T($"Vérification des fichiers de « {name} »", $"Checking the files of \"{name}\""),
                    T("Algosafe vérifie qu'il pourra remplacer chaque fichier par sa version chiffrée. Rien n'est modifié.", "Algosafe checks that it can replace each file with its encrypted version. Nothing is changed."),
                    f => WriteCheck.Run(items(again, f).Where(i => !skipped.Contains(i.Name)).ToList(), access, refused, f.Display, f.Token), canStop: true, quick: true);
            }
            catch (OperationCanceledException) { return null; }
            var issues = report.Denied;
            if (issues.Count == 0)
            {
                if (report.InUse.Count == 0) return skipped;
                switch (AskAboutOpenFiles(name, report.InUse))
                {
                    case OpenFilesChoice.Cancel: return null;
                    case OpenFilesChoice.Skip: skipped.UnionWith(report.InUse.Select(i => i.Name)); return skipped;
                    default: continue;
                }
            }
            _log($"Droits insuffisants avant chiffrement : {issues.Count} élément(s), dont {issues.Count(i => i.CanFix)} modifiable(s) par ce compte.");
            foreach (var i in issues.Take(20)) _log($"Droits insuffisants : {FolderAgent.Names.Of(i.Item.PhysicalPath)} ({i.Item.Kind})");

            using var dialog = new WriteAccessDialog(name, issues);
            dialog.ShowDialog();
            if (dialog.Choice == WriteAccessChoice.Cancel) return null;
            if (dialog.Choice == WriteAccessChoice.Skip)
            {
                skipped.UnionWith(issues.Select(i => i.Item.Name));
                if (report.InUse.Count == 0) return skipped;
                continue; // restent les fichiers ouverts, revus au passage suivant
            }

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

    /// <summary>Montre les fichiers ouverts, avec le programme ou la personne quand on les connaît, et demande quoi faire.</summary>
    private OpenFilesChoice AskAboutOpenFiles(string name, IReadOnlyList<AccessItem> inUse)
    {
        _log($"Fichiers ouverts avant chiffrement : {inUse.Count}.");
        foreach (var i in inUse.Take(20)) _log($"Fichier ouvert : {FolderAgent.Names.Of(i.PhysicalPath)}");
        List<OpenDocument> files;
        try
        {
            files = WorkProgressForm.Run(null, T($"Fichiers ouverts dans « {name} »", $"Open files in \"{name}\""),
                T("Algosafe cherche quel programme ou quelle personne utilise ces fichiers.", "Algosafe is looking for the program or person using these files."), f =>
                {
                    var counter = new Core.Text.ProgressCounter(f.Display, inUse.Count, inUse.Count);
                    int done = 0;
                    counter.Begin(0, inUse[0].Name, 0, 1);
                    return OpenDocuments.Find(inUse, () =>
                    {
                        counter.End();
                        if (++done < inUse.Count) counter.Begin(done, inUse[done].Name, 0, 1);
                    }, f.Token);
                }, canStop: true, quick: true);
        }
        catch (OperationCanceledException) { return OpenFilesChoice.Cancel; }
        using var dialog = new OpenFilesDialog(name, files, OpenDocuments.AskToClose);
        dialog.ShowDialog();
        return dialog.Choice;
    }
}
