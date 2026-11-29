using System.Text.RegularExpressions;

namespace Algosafe.Core.Diagnostics;

/// <summary>
/// Masque, dans un texte de diagnostic (journal de l'agent), ce qui ne doit pas sortir du poste :
/// noms de fichiers, de sous-dossiers et de dossiers, chemins du partage, SID complets et codes papier.
/// Chaque nom est remplacé par une étiquette stable (« [fichier 3] ») : le déroulé reste lisible.
/// </summary>
public sealed partial class ReportMasker
{
    private readonly List<(string Value, string Label)> _names = [];
    private readonly Dictionary<string, string> _labels = new(StringComparer.OrdinalIgnoreCase);
    private int _files, _dirs, _folders, _paths;

    /// <summary>Chemin logique d'un fichier (« Notes/2026/Janvier.txt ») : le chemin entier et chacune de ses parties.</summary>
    public void AddFile(string logicalPath)
    {
        var parts = logicalPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length - 1; i++) AddDirectory(string.Join('/', parts[..(i + 1)]));
        Add(logicalPath, () => $"[fichier {++_files}]");
        if (parts.Length > 1) Add(parts[^1], () => _labels[logicalPath]);
    }

    public void AddDirectory(string logicalPath)
    {
        Add(logicalPath, () => $"[sous-dossier {++_dirs}]");
        var leaf = logicalPath.Split('/')[^1];
        if (leaf != logicalPath) Add(leaf, () => _labels[logicalPath]);
    }

    /// <summary>Dossier relié : son nom local et son chemin sur le partage (et le chemin local qui le contient).</summary>
    public void AddFolder(string localName, string sharePath, string? localPath = null)
    {
        var label = Add(localName, () => $"[dossier {++_folders}]");
        Add(sharePath.TrimEnd('\\', '/'), () => $"[partage {++_paths}]");
        if (localPath is not null) Add(localPath.TrimEnd('\\', '/'), () => $"[local {label}]");
        // Nom du serveur, qui apparaît aussi dans d'autres chemins (liste des services, mises à jour).
        if (sharePath.StartsWith(@"\\") && sharePath[2..].Split('\\', '/')[0] is { Length: > 0 } server) AddSecret(server, "[serveur]");
    }

    /// <summary>Autre texte à masquer (nom du poste, nom de l'utilisateur…).</summary>
    public void AddSecret(string value, string label) { if (value.Length >= 3) Add(value, () => label); }

    private string Add(string value, Func<string> label)
    {
        if (value.Length == 0) return "";
        // Une partie seule trop courte ou sans lettre (« 2026 », « 01 ») masquerait les dates du journal :
        // le chemin entier reste masqué, lui.
        if (!value.Contains('/') && !value.Contains('\\') && (value.Length < 3 || !value.Any(char.IsLetter)))
            return _labels.TryGetValue(value, out var known) ? known : label();
        if (_labels.TryGetValue(value, out var existing)) return existing;
        var l = label();
        _labels[value] = l;
        _names.Add((value, l));
        return l;
    }

    public string Mask(string text)
    {
        // Un seul passage (une étiquette déjà posée n'est jamais remplacée à son tour),
        // les noms les plus longs d'abord : « Notes/Janvier.txt » avant « Notes ».
        if (_names.Count > 0)
        {
            var pattern = string.Join("|", _names.OrderByDescending(n => n.Value.Length).Select(n => Boundary(n.Value)));
            text = Regex.Replace(text, pattern, m => _labels.TryGetValue(m.Value, out var l) ? l : m.Value, RegexOptions.IgnoreCase);
        }
        text = RecoveryCode().Replace(text, "[code masqué]");
        text = DomainSid().Replace(text, m => "S-1-5-21-…-" + m.Groups[1].Value);
        text = KeyId().Replace(text, m => "K-" + m.Groups[1].Value + "…");
        return text;
    }

    /// <summary>Un nom court (« Notes ») ne doit pas être remplacé au milieu d'un mot (« Notesbis »).</summary>
    private static string Boundary(string value)
    {
        var e = Regex.Escape(value);
        var start = char.IsLetterOrDigit(value[0]) ? @"(?<![\p{L}\p{N}])" : "";
        var end = char.IsLetterOrDigit(value[^1]) ? @"(?![\p{L}\p{N}])" : "";
        return start + e + end;
    }

    [GeneratedRegex(@"\d{6}(-\d{6}){7}")]
    private static partial Regex RecoveryCode();

    [GeneratedRegex(@"S-1-5-21-\d+-\d+-\d+-(\d+)")]
    private static partial Regex DomainSid();

    /// <summary>Identifiant d'une personne sans domaine : les 4 premiers caractères suffisent pour s'y retrouver.</summary>
    [GeneratedRegex(@"\bK-([0-9a-f]{4})[0-9a-f]{28}\b")]
    private static partial Regex KeyId();
}
