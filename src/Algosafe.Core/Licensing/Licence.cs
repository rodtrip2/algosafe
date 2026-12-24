using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Updates;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Licensing;

/// <summary>
/// Conditions d'une licence d'Algosafe, émises par l'éditeur : titulaire (personne ou établissement), gratuite ou payante,
/// nombre de postes (indicatif, 0 = sans limite), date de fin (null = sans fin) et applications concernées.
/// <para>
/// Le texte JSON est gardé octet pour octet dans le fichier de licence : c'est lui que l'éditeur signe, avec sa clé de
/// sécurité sur la page de signature (WebAuthn, comme les mises à jour), sans serveur. Une licence se vérifie hors ligne.
/// </para>
/// </summary>
public sealed record LicenceTerms(
    string Id,
    string Licensee,
    string Kind,
    int Seats,
    DateOnly Issued,
    DateOnly? Expires,
    IReadOnlyList<string> Apps,
    string Note)
{
    public const int Format = 1;
    public const string Product = "algosafe";
    public const string Free = "gratuite";
    public const string Paid = "payante";
    public const string Windows = "windows";
    public const string Android = "android";

    public bool IsFree => Kind == Free;
    /// <summary>Même titulaire (casse et espaces de bord ignorés), pour la licence exigée par un parc.</summary>
    public bool IsFor(string licensee) => string.Equals(Licensee.Trim(), licensee.Trim(), StringComparison.OrdinalIgnoreCase);
    public bool Covers(string app) => Apps.Contains(app);
    public bool ExpiredOn(DateOnly day) => Expires is { } end && day > end;

    /// <summary>Texte JSON à signer (même forme que celui que produit la page de signature).</summary>
    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
    {
        ["format"] = Format,
        ["product"] = Product,
        ["id"] = Id,
        ["licensee"] = Licensee,
        ["kind"] = Kind,
        ["seats"] = Seats,
        ["issued"] = Day(Issued),
        ["expires"] = Expires is { } end ? Day(end) : null,
        ["apps"] = Apps,
        ["note"] = Note,
    });

    public static LicenceTerms Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            var r = doc.RootElement;
            if (r.GetProperty("format").GetInt32() != Format) throw new InvalidDataException(T("Licence : format inconnu (Algosafe trop ancien ?).", "Licence: unknown format (Algosafe too old?)."));
            if (r.GetProperty("product").GetString() != Product) throw new InvalidDataException(T("Ce n'est pas une licence d'Algosafe.", "This is not an Algosafe licence."));
            var kind = r.GetProperty("kind").GetString() ?? "";
            if (kind is not (Free or Paid)) throw new InvalidDataException(T("Licence : type inconnu.", "Licence: unknown type."));
            var apps = r.GetProperty("apps").EnumerateArray().Select(a => a.GetString() ?? "").Where(a => a != "").ToList();
            if (apps.Count == 0) throw new InvalidDataException(T("Licence : aucune application concernée.", "Licence: no application covered."));
            var seats = r.GetProperty("seats").GetInt32();
            if (seats < 0) throw new InvalidDataException(T("Licence : nombre de postes invalide.", "Licence: invalid number of seats."));
            var expires = r.GetProperty("expires");
            return new LicenceTerms(
                r.GetProperty("id").GetString() ?? "",
                r.GetProperty("licensee").GetString() ?? "",
                kind, seats,
                ParseDay(r.GetProperty("issued").GetString()),
                expires.ValueKind == JsonValueKind.Null ? null : ParseDay(expires.GetString()),
                apps,
                r.TryGetProperty("note", out var note) ? note.GetString() ?? "" : "");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException(T("Licence illisible.", "Unreadable licence."), ex);
        }
    }

    /// <summary>Date « aaaa-mm-jj » du calendrier grégorien, quels que soient les réglages régionaux de Windows.</summary>
    internal static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    internal static DateOnly ParseDay(string? text) => DateOnly.ParseExact(text ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Phrase courte : « Établissement X — gratuite, 20 postes, jusqu'au 31/12/2027 ».</summary>
    public string Describe()
    {
        var kind = IsFree ? T("gratuite", "free") : T("payante", "paid");
        var seats = Seats == 0 ? T("postes sans limite", "unlimited seats") : T($"{Seats} poste(s)", $"{Seats} seat(s)");
        var end = Expires is { } e ? T($"jusqu'au {e:dd/MM/yyyy}", $"until {e:yyyy-MM-dd}") : T("sans date de fin", "no end date");
        return $"{Licensee} — {kind}, {seats}, {end}";
    }

    /// <summary>Ce que la licence autorise, une ligne par point (fenêtre Réglages).</summary>
    public IReadOnlyList<string> Details()
    {
        var lines = new List<string>
        {
            T("Titulaire : ", "Licensee: ") + Licensee,
            T("Type : ", "Type: ") + (IsFree ? T("gratuite", "free") : T("payante", "paid")),
            T("Postes et téléphones : ", "PCs and phones: ") + (Seats == 0 ? T("sans limite", "unlimited") : Seats.ToString()),
            T("Autorise : ", "Allows: ") + string.Join(T(" ; ", "; "), new[]
            {
                Covers(Windows) ? T("Algosafe pour Windows (mention « Enregistré »)", "Algosafe for Windows (\"Registered\")") : null,
                Covers(Android) ? T("application Android (écriture dans les dossiers)", "Android app (writing in folders)") : null,
            }.Where(x => x is not null).DefaultIfEmpty(string.Join(", ", Apps))),
            T("Validité : ", "Valid: ") + T($"émise le {Issued:dd/MM/yyyy}, ", $"issued on {Issued:yyyy-MM-dd}, ")
                + (Expires is { } e ? T($"jusqu'au {e:dd/MM/yyyy}", $"until {e:yyyy-MM-dd}") : T("sans date de fin", "no end date")),
        };
        if (Note.Length > 0) lines.Add(T("Note : ", "Note: ") + Note);
        if (Id.Length > 0) lines.Add(T("Numéro : ", "Number: ") + Id);
        return lines;
    }
}

/// <summary>
/// Fichier de licence (<c>*.algosafe-licence</c>) : le texte des conditions (octets exacts, base64url) et l'assertion
/// WebAuthn de l'éditeur dont le défi est SHA-256("ALGS-licence-webauthn-v1" ‖ 0 ‖ conditions). Le préfixe distinct
/// empêche de faire passer une signature de mise à jour pour une licence, et inversement.
/// </summary>
public sealed record LicenceFile(byte[] RawTerms, byte[] CredentialId, byte[] AuthenticatorData, byte[] ClientDataJson, byte[] Signature)
{
    public const string Extension = ".algosafe-licence";
    /// <summary>Nom du fichier posé à la racine d'un partage (ou à côté de la liste des services) pour tout l'établissement.</summary>
    public const string SharedName = "licence" + Extension;
    public const int Format = 1;

    private static readonly byte[] Domain = "ALGS-licence-webauthn-v1\0"u8.ToArray();

    public static byte[] Challenge(ReadOnlySpan<byte> rawTerms)
    {
        var data = new byte[Domain.Length + rawTerms.Length];
        Domain.CopyTo(data, 0);
        rawTerms.CopyTo(data.AsSpan(Domain.Length));
        return SHA256.HashData(data);
    }

    public static LicenceFile Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            var r = doc.RootElement;
            if (r.GetProperty("format").GetInt32() != Format) throw new InvalidDataException(T("Fichier de licence : format inconnu (Algosafe trop ancien ?).", "Licence file: unknown format (Algosafe too old?)."));
            return new LicenceFile(
                Base64Url.Decode(r.GetProperty("licence").GetString()),
                Base64Url.Decode(r.GetProperty("credentialId").GetString()),
                Base64Url.Decode(r.GetProperty("authenticatorData").GetString()),
                Base64Url.Decode(r.GetProperty("clientDataJSON").GetString()),
                Base64Url.Decode(r.GetProperty("signature").GetString()));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException(T("Fichier de licence illisible.", "Unreadable licence file."), ex);
        }
    }

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
    {
        ["format"] = Format,
        ["licence"] = Base64Url.Encode(RawTerms),
        ["credentialId"] = Base64Url.Encode(CredentialId),
        ["authenticatorData"] = Base64Url.Encode(AuthenticatorData),
        ["clientDataJSON"] = Base64Url.Encode(ClientDataJson),
        ["signature"] = Base64Url.Encode(Signature),
    }, new JsonSerializerOptions { WriteIndented = true });
}

/// <summary>Résultat de la vérification d'une licence pour une application, à une date.</summary>
/// <param name="SignedBy">Nom de la clé de l'éditeur qui a signé (« YubiKey principale »…), quand la signature est bonne.</param>
public sealed record LicenceStatus(string? Path, LicenceTerms? Terms, string? Problem, string? SignedBy = null)
{
    /// <summary>Licence signée par l'éditeur, en cours de validité et couvrant l'application.</summary>
    public bool Valid => Terms is not null && Problem is null;

    public static readonly LicenceStatus None = new(null, null, T("aucune licence", "no licence"));

    /// <summary>Phrase pour l'utilisateur : « Enregistré : … » ou « Non enregistré (…) ».</summary>
    public string Describe() => Valid
        ? T("Enregistré : ", "Registered: ") + Terms!.Describe()
        : T("Non enregistré", "Not registered") + (Problem is null ? "" : $" ({Problem})");

    /// <summary>Détail complet : état, autorisations, clé qui a signé, fichier.</summary>
    public IReadOnlyList<string> Details()
    {
        var lines = new List<string> { Valid ? T("Enregistré", "Registered") : Describe() };
        if (Terms is not null)
        {
            if (!Valid) lines.Add(T("Conditions lues (non garanties) :", "Terms read (not guaranteed):"));
            lines.AddRange(Terms.Details());
        }
        if (SignedBy is not null) lines.Add(T($"Signée par : {SignedBy} (clé de l'éditeur)", $"Signed by: {SignedBy} (publisher key)"));
        if (Path is not null) lines.Add(T("Fichier : ", "File: ") + Path);
        return lines;
    }
}

/// <summary>
/// Vérifie les licences et les cherche aux endroits connus. Sans licence, rien n'est bloqué sur Windows ; le nombre de postes est appliqué par <see cref="Seats"/>. La licence est
/// affichée. L'application Android s'en sert pour permettre l'écriture (avec ou sans abonnement).
/// </summary>
public static class Licences
{
    /// <summary>Dossier local des licences ajoutées à la main sur ce poste.</summary>
    public static string LocalFolder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe", "licences");

    /// <summary>Vérifie un fichier de licence (octets) pour <paramref name="app"/> au jour <paramref name="today"/>.</summary>
    public static LicenceStatus Check(EditorKeys? keys, byte[] fileBytes, string app, DateOnly today, string? path = null)
    {
        LicenceFile file;
        LicenceTerms terms;
        try
        {
            file = LicenceFile.Parse(fileBytes);
            terms = LicenceTerms.Parse(file.RawTerms);
        }
        catch (InvalidDataException ex) { return new(path, null, ex.Message); }
        if (keys is null)
            return new(path, terms, T("aucune clé de l'éditeur dans cette version d'Algosafe", "no publisher key in this version of Algosafe"));
        if (EditorSignature.AssertionProblem(keys, LicenceFile.Challenge(file.RawTerms), file.CredentialId, file.AuthenticatorData,
                file.ClientDataJson, file.Signature, T("la signature ne porte pas sur cette licence", "the signature is not for this licence")) is { } problem)
            return new(path, terms, problem);
        var signer = keys.Keys.FirstOrDefault(k => k.CredentialId.AsSpan().SequenceEqual(file.CredentialId))?.Name;
        if (!terms.Covers(app)) return new(path, terms, T("licence pour une autre application", "licence for another application"), signer);
        if (terms.ExpiredOn(today)) return new(path, terms, T($"licence expirée le {terms.Expires:dd/MM/yyyy}", $"licence expired on {terms.Expires:yyyy-MM-dd}"), signer);
        return new(path, terms, null, signer);
    }

    /// <summary>
    /// Cherche la meilleure licence : fichiers <c>*.algosafe-licence</c> du dossier local et des dossiers donnés (racine du
    /// partage, dossier de la liste des services…). Une licence valide l'emporte, puis celle du titulaire
    /// <paramref name="licensee"/> exigé par le parc, la plus lointaine date de fin et le plus grand nombre de postes.
    /// </summary>
    public static LicenceStatus Find(EditorKeys? keys, string app, DateOnly today, IEnumerable<string?> folders, string? licensee = null)
    {
        var results = new List<LicenceStatus>();
        foreach (var folder in folders.Prepend(LocalFolder).Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] files;
            try { files = Directory.Exists(folder) ? Directory.GetFiles(folder!, "*" + LicenceFile.Extension) : []; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files)
            {
                try { results.Add(Check(keys, Files.ShareLimits.ReadAllBytes(f, 64 * 1024), app, today, f)); }
                catch (InvalidDataException ex) { results.Add(new(f, null, ex.Message)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return results
            .OrderByDescending(r => r.Valid)
            .ThenByDescending(r => licensee is not null && r.Terms?.IsFor(licensee) == true)
            .ThenByDescending(r => r.Terms is null ? DateOnly.MinValue : r.Terms.Expires ?? DateOnly.MaxValue)
            .ThenByDescending(r => r.Terms?.Seats switch { null => -1, 0 => int.MaxValue, var n => n })
            .FirstOrDefault() ?? LicenceStatus.None;
    }

    /// <summary>Copie un fichier de licence dans le dossier local (après vérification) ; renvoie son nouveau chemin.</summary>
    public static string Install(string sourcePath, EditorKeys? keys, string app, DateOnly today)
    {
        var bytes = Files.ShareLimits.ReadAllBytes(sourcePath, 64 * 1024);
        var status = Check(keys, bytes, app, today, sourcePath);
        if (!status.Valid) throw new InvalidDataException(T("Licence refusée : ", "Licence refused: ") + status.Problem);
        Directory.CreateDirectory(LocalFolder);
        var target = System.IO.Path.Combine(LocalFolder, (status.Terms!.Id is { Length: > 0 } id ? Safe(id) : "licence") + LicenceFile.Extension);
        File.WriteAllBytes(target, bytes);
        return target;
    }

    /// <summary>
    /// Dépose une licence valide dans un dossier partagé (racine du partage, dossier du parc ou de la liste des services) :
    /// tous les postes qui suivent ce dossier la trouvent seuls (0.35.0). Nom <see cref="LicenceFile.SharedName"/>, ou
    /// <c>licence-&lt;numéro&gt;</c> si une autre licence y est déjà. Renvoie le chemin écrit (ou déjà présent, à l'identique).
    /// </summary>
    public static string Publish(string sourcePath, string folder, EditorKeys? keys, string app, DateOnly today)
    {
        var bytes = Files.ShareLimits.ReadAllBytes(sourcePath, 64 * 1024);
        var status = Check(keys, bytes, app, today, sourcePath);
        if (!status.Valid) throw new InvalidDataException(T("Licence refusée : ", "Licence refused: ") + status.Problem);
        var target = System.IO.Path.Combine(folder, LicenceFile.SharedName);
        if (File.Exists(target))
        {
            if (File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) return target;
            target = System.IO.Path.Combine(folder, "licence-" + (Safe(status.Terms!.Id) is { Length: > 0 } id ? id : Guid.NewGuid().ToString("N")) + LicenceFile.Extension);
            if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) return target;
        }
        var tmp = target + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, target, overwrite: true);
        return target;
    }

    /// <summary>
    /// Garde sur ce poste une copie d'une licence valide trouvée sur le partage (0.35.0) : elle reste reconnue partage
    /// injoignable (sinon un parc qui exige une licence passerait en lecture seule hors réseau). Rien si elle y est déjà.
    /// </summary>
    public static void KeepLocalCopy(LicenceStatus status)
    {
        if (!status.Valid || status.Path is null || status.Terms!.Id is not { Length: > 0 } id) return;
        var local = System.IO.Path.GetFullPath(LocalFolder).TrimEnd('\\', '/');
        if (string.Equals(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(status.Path))?.TrimEnd('\\', '/'), local, StringComparison.OrdinalIgnoreCase)) return;
        var target = System.IO.Path.Combine(LocalFolder, Safe(id) + LicenceFile.Extension);
        try
        {
            var bytes = Files.ShareLimits.ReadAllBytes(status.Path, 64 * 1024);
            if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) return;
            Directory.CreateDirectory(LocalFolder);
            File.WriteAllBytes(target, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string Safe(string s) => new(s.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(64).ToArray());
}
