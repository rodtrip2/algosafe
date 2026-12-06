using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Recovery;

/// <summary>
/// Avis d'utilisation d'une clé de récupération, déposé dans <c>.algosafe/avis</c> du dossier concerné.
/// Il est signé par la clé de récupération elle-même (RSA-PSS) : le détenteur n'a pas besoin d'identité
/// Algosafe, et personne d'autre ne peut fabriquer un avis au nom de cette clé.
/// </summary>
public sealed record RecoveryNotice(
    int Format,
    Guid NoticeId,
    Guid FolderId,
    string Label,
    byte[] RecoveryPublicKey,
    DateTimeOffset Timestamp,
    string Machine,
    string Account,
    string Target,
    string? Reason,
    byte[]? Signature = null)
{
    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json.Options);
    public static RecoveryNotice FromJson(byte[] json) =>
        JsonSerializer.Deserialize<RecoveryNotice>(json, Json.Options) ?? throw new InvalidDataException(T("Avis vide.", "Empty notice."));
    public byte[] SignedBytes() => Primitives.Concat("ALGS-avis-recuperation-v1"u8.ToArray(), (this with { Signature = null }).ToJson());
}

/// <summary>Un avis lu sur le partage, avec le résultat de sa vérification.</summary>
public sealed record NoticeReport(string File, RecoveryNotice? Notice, bool Valid, string? Problem)
{
    public string Describe() => Notice is null || !Valid
        ? T($"Avis non vérifiable ({System.IO.Path.GetFileName(File)}) : {Problem}", $"Unverifiable notice ({System.IO.Path.GetFileName(File)}): {Problem}")
        : T($"{Notice.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm} — clé « {Notice.Label} » utilisée par {Notice.Account} sur {Notice.Machine} : {Notice.Target}", $"{Notice.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm} — key \"{Notice.Label}\" used by {Notice.Account} on {Notice.Machine}: {Notice.Target}")
          + (string.IsNullOrWhiteSpace(Notice.Reason) ? "" : T($" (motif : {Notice.Reason})", $" (reason: {Notice.Reason})"));
}

/// <summary>
/// Création, dépôt et vérification des avis de récupération. L'outil dépose l'avis AVANT de déchiffrer ;
/// si le partage est injoignable, l'avis attend sur le poste et part à la prochaine utilisation de l'outil
/// (décision du 25/11). C'est une mesure de transparence : un outil modifié pourrait s'en passer, mais
/// l'outil officiel ne déchiffre jamais sans avoir déposé ou mis en attente l'avis.
/// </summary>
public static class RecoveryNotices
{
    public const int CurrentFormat = 1;
    public const string DirectoryName = "avis";

    public static string DirectoryOf(string folder) => Path.Combine(folder, FolderJournal.MetaDirectory, DirectoryName);

    public static RecoveryNotice Create(Guid folderId, RecoveryKey recoveryKey, string label, string target, string? reason,
        string? machine = null, string? account = null)
    {
        var notice = new RecoveryNotice(CurrentFormat, Guid.NewGuid(), folderId, label, recoveryKey.PublicKey,
            DateTimeOffset.UtcNow, machine ?? Environment.MachineName, account ?? $@"{Environment.UserDomainName}\{Environment.UserName}",
            target, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim());
        return notice with { Signature = recoveryKey.Rsa.SignData(notice.SignedBytes(), HashAlgorithmName.SHA256, RSASignaturePadding.Pss) };
    }

    /// <summary>Dépose l'avis dans le dossier ; ne remplace jamais un avis existant.</summary>
    public static string Write(string folder, RecoveryNotice notice)
    {
        var dir = DirectoryOf(folder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{notice.Timestamp.UtcDateTime:yyyyMMdd-HHmmss}-{notice.NoticeId:N}.json");
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        fs.Write(notice.ToJson());
        return path;
    }

    /// <summary>
    /// Vérifie un avis : bon dossier, clé de récupération déclarée dans le journal du dossier (à n'importe quelle époque),
    /// signature de cette clé.
    /// </summary>
    public static string? Problem(RecoveryNotice n, FolderJournal journal)
    {
        if (n.Format != CurrentFormat) return T("format inconnu", "unknown format");
        if (n.FolderId != journal.Current.FolderId) return T("avis d'un autre dossier", "notice from another folder");
        if (!journal.Entries.SelectMany(e => e.Recovery).Any(r => r.PublicKey.AsSpan().SequenceEqual(n.RecoveryPublicKey)))
            return T("clé de récupération inconnue de ce dossier", "recovery key unknown to this folder");
        if (n.Signature is null) return T("avis non signé", "unsigned notice");
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(RecoveryKeys.RsaPublicKey(n.RecoveryPublicKey), out _);
            return rsa.VerifyData(n.SignedBytes(), n.Signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss) ? null : T("signature invalide", "invalid signature");
        }
        catch (Exception e) when (e is CryptographicException or InvalidDataException) { return T("signature invalide", "invalid signature"); }
    }

    /// <summary>Tous les avis du dossier, du plus ancien au plus récent.</summary>
    public static IReadOnlyList<NoticeReport> Read(string folder, FolderJournal journal)
    {
        var dir = DirectoryOf(folder);
        if (!Directory.Exists(dir)) return [];
        var reports = new List<NoticeReport>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.Ordinal))
        {
            try
            {
                var n = RecoveryNotice.FromJson(File.ReadAllBytes(file));
                var problem = Problem(n, journal);
                reports.Add(new NoticeReport(file, n, problem is null, problem));
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                reports.Add(new NoticeReport(file, null, false, "fichier illisible"));
            }
        }
        return reports;
    }

    /// <summary>Clé stable d'un avis (identifiant s'il est lisible, sinon nom de fichier), pour se souvenir des avis déjà vus.</summary>
    public static string KeyOf(NoticeReport r) => r.Notice is { } n && r.Valid ? n.NoticeId.ToString("N") : "fichier:" + Path.GetFileName(r.File);

    // ---------- File d'attente sur le poste (partage injoignable) ----------

    private sealed record Pending(string Folder, RecoveryNotice Notice);

    public static string DefaultQueue => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe", "avis-en-attente");

    /// <summary>Dépose l'avis, ou le met en attente sur le poste si le dossier est injoignable. Renvoie vrai s'il est déposé.</summary>
    public static bool Deliver(string folder, RecoveryNotice notice, string? queue = null)
    {
        try { Write(folder, notice); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var dir = queue ?? DefaultQueue;
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, notice.NoticeId.ToString("N") + ".json"),
                JsonSerializer.SerializeToUtf8Bytes(new Pending(Path.GetFullPath(folder), notice), Json.Options));
            return false;
        }
    }

    /// <summary>Envoie les avis en attente dont le dossier est de nouveau joignable. Renvoie le nombre d'avis envoyés.</summary>
    public static int FlushQueue(string? queue = null)
    {
        var dir = queue ?? DefaultQueue;
        if (!Directory.Exists(dir)) return 0;
        int sent = 0;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                var p = JsonSerializer.Deserialize<Pending>(File.ReadAllBytes(file), Json.Options);
                if (p is null || !Directory.Exists(Path.Combine(p.Folder, FolderJournal.MetaDirectory))) continue;
                try { Write(p.Folder, p.Notice); }
                catch (IOException) when (File.Exists(Path.Combine(DirectoryOf(p.Folder), $"{p.Notice.Timestamp.UtcDateTime:yyyyMMdd-HHmmss}-{p.Notice.NoticeId:N}.json"))) { }
                File.Delete(file);
                sent++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return sent;
    }
}
