using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Core.Files;

/// <summary>
/// Ce que montre le dossier chiffré du partage à quelqu'un qui l'ouvre dans l'Explorateur : les fichiers, rien d'autre.
/// Le dossier technique <c>.algosafe</c> et les en-têtes des sous-dossiers (<c>.algosafe-dossier</c>) sont marqués
/// « cachés », et un avis texte, en tête de liste, explique que les fichiers sont chiffrés par Algosafe : des fichiers
/// aux noms illisibles ne doivent pas faire croire à un rançongiciel.
///
/// Rien ne change dans le format : l'attribut « caché » n'est pas lu par Algosafe, et l'avis est ignoré par les
/// parcours du dossier (ni fichier en clair à chiffrer, ni fichier chiffré).
/// </summary>
public static class ShareView
{
    /// <summary>
    /// Noms de l'avis (français, anglais). Le « ! » le place avant les fichiers chiffrés, dont le nom commence par un
    /// chiffre ou une lettre, dans le tri par nom de l'Explorateur. Le premier poste choisit la langue ; les autres gardent
    /// l'avis existant (sinon deux postes de langues différentes l'écriraient tour à tour).
    /// </summary>
    public const string NoticeName = "! Fichiers chiffrés par Algosafe.txt", NoticeNameEnglish = "! Files encrypted by Algosafe.txt";

    public static readonly string[] NoticeNames = [NoticeName, NoticeNameEnglish];

    /// <summary>Première ligne de l'avis : sert aussi à reconnaître un avis écrit par Algosafe (jamais d'écrasement d'un fichier de l'utilisateur).</summary>
    internal const string Marker = "Fichiers chiffrés par Algosafe — Files encrypted by Algosafe";

    public static bool IsNotice(string fileName) => NoticeNames.Any(n => n.Equals(fileName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Texte de l'avis, dans les deux langues, identique sur tous les postes.</summary>
    public static string NoticeText() => string.Join("\r\n",
        Marker,
        "",
        "Les fichiers de ce dossier sont chiffrés par Algosafe, un logiciel de chiffrement de fichiers.",
        "Ce n'est PAS un rançongiciel ni une panne : rien n'est perdu et personne ne demande de rançon.",
        "",
        "Les membres du dossier les ouvrent normalement, grâce à Algosafe installé sur leur ordinateur.",
        "Pour y avoir accès, demandez au propriétaire du dossier de vous ajouter (menu « Partager » d'Algosafe).",
        "Ne renommez, ne déplacez et ne supprimez pas les fichiers ni le dossier caché .algosafe : ils seraient refusés ou perdus.",
        "",
        "The files in this folder are encrypted by Algosafe, a file encryption program.",
        "This is NOT ransomware and nothing is broken: nothing is lost and nobody is asking for a ransom.",
        "",
        "Members of the folder open them as usual, with Algosafe installed on their computer.",
        "To get access, ask the folder's owner to add you (Algosafe \"Share\" menu).",
        "Do not rename, move or delete the files or the hidden .algosafe folder: they would be rejected or lost.",
        "",
        "https://rodtrip2.github.io/algosafe/",
        "");

    /// <summary>
    /// Met le dossier du partage en ordre : avis présent (dans la langue de <paramref name="english"/> s'il faut le
    /// créer), éléments techniques cachés. Renvoie le nombre d'éléments changés (0 : déjà en ordre). Sans droit d'écriture,
    /// rien n'est changé et aucune erreur n'est levée : un lecteur seul n'y peut rien.
    /// </summary>
    public static int Tidy(string folder, bool english)
    {
        int changed = 0;
        if (EnsureNotice(folder, english)) changed++;
        if (Hide(Path.Combine(folder, FolderJournal.MetaDirectory))) changed++;
        // En-têtes des sous-dossiers chiffrés (répertoires <identifiant>), à tous les niveaux.
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            string[] subs;
            try { subs = Directory.GetDirectories(pending.Pop()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var sub in subs)
            {
                if (!Guid.TryParse(Path.GetFileName(sub), out _)) continue;
                if (Hide(Path.Combine(sub, SecureFolder.DirectoryMetaFile))) changed++;
                pending.Push(sub);
            }
        }
        return changed;
    }

    /// <summary>Écrit l'avis s'il manque (ou s'il a été modifié). Un fichier de même nom qui n'est pas un avis d'Algosafe est laissé.</summary>
    public static bool EnsureNotice(string folder, bool english)
    {
        var text = NoticeText();
        try
        {
            foreach (var name in NoticeNames)
            {
                var existing = Path.Combine(folder, name);
                if (!File.Exists(existing)) continue;
                var content = File.ReadAllText(existing);
                if (content == text || !content.StartsWith(Marker, StringComparison.Ordinal)) return false;
                File.SetAttributes(existing, FileAttributes.Normal);
                File.WriteAllText(existing, text, new System.Text.UTF8Encoding(true)); // BOM : le Bloc-notes et les anciens éditeurs lisent les accents
                File.SetAttributes(existing, FileAttributes.ReadOnly);
                return true;
            }
            var path = Path.Combine(folder, english ? NoticeNameEnglish : NoticeName);
            File.WriteAllText(path, text, new System.Text.UTF8Encoding(true));
            File.SetAttributes(path, FileAttributes.ReadOnly);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Retire l'avis (retrait du chiffrement : les fichiers redeviennent ordinaires).</summary>
    public static void RemoveNotice(string folder)
    {
        foreach (var name in NoticeNames)
        {
            var path = Path.Combine(folder, name);
            try
            {
                if (!File.Exists(path) || !File.ReadAllText(path).StartsWith(Marker, StringComparison.Ordinal)) continue;
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool Hide(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.Hidden)) return false;
            info.Attributes |= FileAttributes.Hidden;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
