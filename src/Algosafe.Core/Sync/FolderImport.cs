using Algosafe.Core.Keys;
using Algosafe.Core.Text;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Sync;

/// <summary>
/// Chiffrer sur place un dossier ordinaire (en clair) : le dossier devient un dossier Algosafe, puis chacun de ses
/// fichiers est chiffré à son chemin, vérifié en le déchiffrant, et seulement alors effacé en clair
/// (<see cref="SecureFolder.EncryptPlainFile"/>). Le chemin du dossier sur le partage ne change pas.
/// </summary>
public static class FolderImport
{
    /// <summary>Ce que contient le dossier, et ce qui empêche de le chiffrer sur place.</summary>
    /// <param name="Blockers">Raisons de refuser (vide : on peut y aller).</param>
    public sealed record Survey(int Files, long Bytes, int Directories, List<string> Blockers)
    {
        /// <summary>Chemins des fichiers comptés, pour contrôler les droits avant de chiffrer (<see cref="WriteCheck"/>).</summary>
        public List<string> FilePaths { get; init; } = [];

        /// <summary>Sous-dossiers dont le contenu ne peut pas être listé (droits) : leurs fichiers ne sont pas comptés.</summary>
        public List<string> Unreadable { get; init; } = [];
    }

    /// <summary>Résultat d'un passage : fichiers chiffrés, ceux restés en clair avec la raison, et ceux pas encore traités (arrêt).</summary>
    /// <param name="Skipped">Éléments laissés en clair à la demande de la personne (droits insuffisants, fichier ouvert).</param>
    public sealed record Result(int Encrypted, long Bytes, List<(string Path, string Reason)> Failed, int NotDone = 0, int Skipped = 0);

    /// <summary>
    /// Inventaire avant import. Refuse un dossier qui est déjà un dossier Algosafe, qui est dans un dossier Algosafe,
    /// ou dont un élément porterait un nom réservé par le format (sous-dossier nommé comme un identifiant, métadonnées).
    /// Un dossier Algosafe rangé dedans et les dossiers techniques (annuaire, liste des services, parc, fiches de présence)
    /// ne sont ni comptés ni chiffrés : ils restent tels quels sur le partage.
    /// </summary>
    /// <param name="progress">Nombre de fichiers trouvés et sous-dossier en cours (total inconnu : la barre défile).</param>
    /// <exception cref="OperationCanceledException">Arrêt demandé.</exception>
    public static Survey Inspect(string folder, IProgress<WorkProgress>? progress = null, CancellationToken cancel = default)
    {
        var blockers = new List<string>();
        folder = Path.GetFullPath(folder).TrimEnd('\\', '/');
        if (!Directory.Exists(folder)) return new Survey(0, 0, 0, [T("Dossier introuvable.", "Folder not found.")]);
        if (FolderJournal.Exists(folder)) blockers.Add(T("C'est déjà un dossier Algosafe.", "This is already an Algosafe folder."));
        else if (EnclosingAlgosafeFolder(folder) is { } outer)
            blockers.Add(T($"Ce dossier est rangé dans le dossier Algosafe « {outer} » : ajoutez plutôt celui-ci.", $"This folder is inside the Algosafe folder \"{outer}\": add that one instead."));
        int files = 0, dirs = 0;
        long bytes = 0;
        var reserved = new List<string>();
        List<string> paths = [], unreadable = [];
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            progress?.Report(new WorkProgress(0, 0, Name: T($"{files:N0} fichier(s) trouvé(s)", $"{files:N0} file(s) found") + (dir == folder ? "" : " — " + Relative(folder, dir))));
            string[] inside, subs;
            try { (inside, subs) = (Directory.GetFiles(dir), Directory.GetDirectories(dir)); }
            catch (UnauthorizedAccessException) when (dir != folder) { unreadable.Add(dir); continue; }
            foreach (var f in inside)
            {
                var name = Path.GetFileName(f);
                if (IsShellNoise(name)) continue;
                if (dir == folder && Files.ShareView.IsNotice(name)) continue; // avis d'un ancien chiffrement : remplacé, pas chiffré
                // Au premier niveau, un « .sec » serait pris pour un fichier déjà chiffré et resterait en clair.
                if (dir == folder && (name.Equals(SecureFolder.DirectoryMetaFile, StringComparison.OrdinalIgnoreCase) || name.EndsWith(".sec", StringComparison.OrdinalIgnoreCase)))
                    reserved.Add(Relative(folder, f));
                files++;
                paths.Add(f);
                bytes += new FileInfo(f).Length;
            }
            foreach (var d in subs)
            {
                var name = Path.GetFileName(d);
                // Reste d'un retrait du chiffrement (journal et marque) : effacé quand le dossier redevient un dossier Algosafe.
                if (dir == folder && name.Equals(FolderDecryption.ArchiveDirectory, StringComparison.OrdinalIgnoreCase)) continue;
                // Annuaire, liste des services, parc, fiches de présence d'un dossier Algosafe rangé ici : laissés en place, pas chiffrés.
                if (Files.TechnicalFolders.IsTechnical(name)) continue;
                // Dossier Algosafe déjà chiffré rangé ici : il garde sa place et sa liste d'accès, rien n'y est touché.
                if (FolderJournal.Exists(d)) continue;
                // Au premier niveau, ces noms sont ceux du format : ils seraient pris pour des sous-dossiers chiffrés ou des métadonnées.
                if (dir == folder && (Guid.TryParse(name, out _) || name.Equals(FolderJournal.MetaDirectory, StringComparison.OrdinalIgnoreCase)))
                    reserved.Add(Relative(folder, d));
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; // lien : son contenu est ailleurs
                dirs++;
                pending.Push(d);
            }
        }
        if (reserved.Count > 0)
            blockers.Add(T($"Ces éléments portent un nom réservé par Algosafe ; renommez-les d'abord : {string.Join(", ", reserved.Take(5))}{(reserved.Count > 5 ? "…" : "")}",
                           $"These items have a name reserved by Algosafe; rename them first: {string.Join(", ", reserved.Take(5))}{(reserved.Count > 5 ? "…" : "")}"));
        return new Survey(files, bytes, dirs, blockers) { FilePaths = paths, Unreadable = unreadable };
    }

    /// <summary>Le dossier Algosafe qui contient <paramref name="path"/> (lui compris), ou null.</summary>
    public static string? EnclosingAlgosafeFolder(string path)
    {
        var dir = Path.GetFullPath(path).TrimEnd('\\', '/');
        while (!string.IsNullOrEmpty(dir))
        {
            try { if (FolderJournal.Exists(dir)) return dir; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var parent = Path.GetDirectoryName(dir);
            if (parent is null || parent == dir) break;
            dir = parent;
        }
        return null;
    }

    /// <summary>
    /// Chiffre tous les fichiers en clair du dossier (déjà devenu dossier Algosafe). Un fichier ouvert ailleurs, modifié
    /// pendant l'opération ou au nom impossible reste en clair et figure dans <see cref="Result.Failed"/> ; on peut relancer.
    /// Un arrêt demandé par <paramref name="cancel"/> prend effet entre deux fichiers.
    /// </summary>
    /// <param name="progress">
    /// Avancement en octets (pondérés par les trois passages sur chaque fichier), signalé aussi pendant un gros fichier :
    /// la barre ne reste pas figée et le temps restant peut être estimé.
    /// </param>
    /// <param name="skip">Éléments à laisser en clair (chemins relatifs séparés par « / »), choisis par la personne.</param>
    public static Result Run(SecureFolder folder, IProgress<WorkProgress>? progress = null, CancellationToken cancel = default, IReadOnlySet<string>? skip = null)
    {
        var (plain, failed, skipped) = Sort(folder, skip);
        var batch = folder.StartPlainBatch();
        int done = 0, tried = 0;
        long bytes = 0;
        var counter = new ProgressCounter(progress, plain.Sum(Weight), plain.Count);
        for (int i = 0; i < plain.Count; i++)
        {
            var p = plain[i];
            counter.Begin(i, p.LogicalPath, p.Length, Weight(p));
            if (cancel.IsCancellationRequested) break; // arrêt entre deux fichiers : le reste attend un prochain passage
            tried++;
            try
            {
                folder.EncryptPlainFile(p, counter.Add, batch);
                done++;
                bytes += p.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                failed.Add((p.LogicalPath, ex.Message));
            }
            counter.End();
        }
        if (!cancel.IsCancellationRequested) counter.Finish(plain.Count);
        return new Result(done, bytes, failed, plain.Count - tried, skipped);
    }

    /// <summary>
    /// Fichiers à chiffrer, sans ceux que la personne a choisi de laisser en clair ; un sous-dossier illisible figure
    /// d'office parmi les échecs (son contenu est inconnu), sauf s'il a été laissé volontairement.
    /// </summary>
    public static (List<SecureFolder.PlainFile> Plain, List<(string Path, string Reason)> Failed, int Skipped) Sort(SecureFolder folder, IReadOnlySet<string>? skip)
    {
        var unreadable = new List<string>();
        var all = folder.FindPlainFiles(unreadable);
        bool Kept(string name) => skip?.Contains(name) == true;
        var plain = all.Where(p => !Kept(p.LogicalPath)).ToList();
        var failed = unreadable.Where(d => !Kept(d)).Select(d => (d, T("sous-dossier illisible avec vos droits", "subfolder not readable with your rights"))).ToList();
        return (plain, failed, all.Count - plain.Count + unreadable.Count - failed.Count);
    }

    /// <summary>
    /// Poids d'un fichier dans la barre : ses trois passages, plus un forfait pour ce qui ne dépend pas de sa taille
    /// (ouverture sur le partage, journal, effacement), qui domine pour les petits fichiers.
    /// </summary>
    private static long Weight(SecureFolder.PlainFile p) => SecureFolder.EncryptPasses * p.Length + PerFileCost;

    /// <summary>Coût fixe d'un fichier, compté comme 256 Ko de contenu.</summary>
    internal const long PerFileCost = 256 * 1024;

    private static bool IsShellNoise(string name) =>
        name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase) || name.Equals(".ds_store", StringComparison.OrdinalIgnoreCase);

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path);
}
