using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Invitations;

/// <summary>
/// Invitation à distance (0.25.0) : un fichier envoyé par un canal (e-mail, lien, dossier partagé) et un code à usage
/// unique envoyé par un autre (SMS, appel, messagerie). Le code (125 bits) authentifie les deux sens : l'invité sait que
/// l'invitation vient bien de l'administrateur et vise le bon dossier (empreinte de sa première entrée de journal, épinglée),
/// l'administrateur sait que la réponse vient bien de la personne qui a reçu le code. Le journal du dossier ne change pas :
/// la personne est ajoutée comme membre sans domaine, son empreinte vérifiée par le code au lieu de la voix.
/// </summary>
/// <param name="Sealed">Nom du dossier et emplacement du stockage, chiffrés par une clé tirée du code.</param>
/// <param name="Mac">HMAC-SHA256 (clé tirée du code) de tout le reste.</param>
public sealed record Invitation(int Format, Guid Id, Guid FolderId, byte[] GenesisHash, string InviterSid, byte[] InviterSigningKey,
    string InviterName, Role Role, DateTimeOffset Expires, byte[] Sealed, byte[] Mac)
{
    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json.Options);

    public static Invitation FromJson(byte[] json) =>
        JsonSerializer.Deserialize<Invitation>(json, Json.Options) ?? throw new InvalidDataException(T("Invitation vide.", "Empty invitation."));

    internal byte[] MacBytes() => Primitives.Concat("ALGI-invitation-v1"u8.ToArray(), (this with { Mac = [] }).ToJson());
}

/// <summary>Réponse de l'invité : sa fiche publique sans domaine, authentifiée par le code.</summary>
public sealed record InvitationResponse(int Format, Guid InvitationId, IdentityRecord Identity, byte[] Mac)
{
    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json.Options);

    public static InvitationResponse FromJson(byte[] json) =>
        JsonSerializer.Deserialize<InvitationResponse>(json, Json.Options) ?? throw new InvalidDataException(T("Réponse vide.", "Empty response."));

    internal byte[] MacBytes() => Primitives.Concat("ALGI-reponse-v1"u8.ToArray(), (this with { Mac = [] }).ToJson());
}

/// <summary>Contenu d'une invitation ouverte avec le bon code.</summary>
public sealed record OpenedInvitation(Invitation Invitation, string FolderName, string? Location);

internal sealed record SealedDetails(string FolderName, string? Location);

public static class InvitationRules
{
    public const int CurrentFormat = 1;
    public const string Extension = ".algosafe-invitation";
    public const string ResponseExtension = ".algosafe-reponse";

    /// <summary>Durée de validité d'une invitation (décision du 05/12).</summary>
    public static readonly TimeSpan Validity = TimeSpan.FromDays(7);

    /// <summary>Dossier, sous les métadonnées du dossier partagé, où l'invité peut déposer sa réponse.</summary>
    public static string ResponseDirectory(string sharedFolder) => Path.Combine(sharedFolder, FolderJournal.MetaDirectory, "invitations");

    public static string ResponsePath(string sharedFolder, Guid invitationId) => Path.Combine(ResponseDirectory(sharedFolder), invitationId.ToString("N") + ResponseExtension);

    // ---------- Code ----------

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; // base 32 de Crockford : sans I, L, O, U
    private const int CodeLength = 25; // 125 bits

    /// <summary>Nouveau code : 5 groupes de 5 caractères (« 7K2QF-… »).</summary>
    public static string NewCode()
    {
        var chars = new char[CodeLength];
        for (int i = 0; i < CodeLength; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return FormatCode(new string(chars));
    }

    public static string FormatCode(string normalized) =>
        string.Join("-", Enumerable.Range(0, normalized.Length / 5).Select(i => normalized.Substring(i * 5, 5)));

    /// <summary>Code saisi → 25 caractères (espaces et tirets ignorés, O lu 0, I et L lus 1) ; erreur s'il est mal formé.</summary>
    public static string NormalizeCode(string code)
    {
        var sb = new StringBuilder();
        foreach (var c in code.ToUpperInvariant())
        {
            if (c is ' ' or '-' or '\t') continue;
            var d = c switch { 'O' => '0', 'I' or 'L' => '1', _ => c };
            if (!Alphabet.Contains(d)) throw new FormatException(T($"Caractère « {c} » impossible dans un code d'invitation.", $"Character \"{c}\" cannot appear in an invitation code."));
            sb.Append(d);
        }
        if (sb.Length != CodeLength) throw new FormatException(T($"Le code d'invitation compte {CodeLength} caractères (5 groupes de 5).", $"The invitation code has {CodeLength} characters (5 groups of 5)."));
        return sb.ToString();
    }

    private static byte[] Key(string code, Guid id, string purpose) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.ASCII.GetBytes(NormalizeCode(code)), 32, id.ToByteArray(), Encoding.ASCII.GetBytes("algosafe-invitation-v1/" + purpose));

    // ---------- Administrateur ----------

    /// <summary>Crée une invitation et son code (à envoyer par deux canaux différents).</summary>
    public static (Invitation Invitation, string Code) Create(Guid folderId, byte[] genesisHash, string inviterSid, byte[] inviterSigningKey, string inviterName,
        Role role, string folderName, string? location, DateTimeOffset now)
    {
        if (role == Role.Owner) throw new ArgumentException(T("On ne peut pas inviter un propriétaire : transmettez la propriété ensuite.", "You cannot invite an owner: hand ownership over afterwards."));
        var code = NewCode();
        var id = Guid.NewGuid();
        var details = JsonSerializer.SerializeToUtf8Bytes(new SealedDetails(folderName, string.IsNullOrWhiteSpace(location) ? null : location.Trim()), Json.Options);
        var invitation = new Invitation(CurrentFormat, id, folderId, genesisHash, inviterSid, inviterSigningKey, inviterName, role, now + Validity,
            Primitives.Seal(Key(code, id, "details"), details, id.ToByteArray()), []);
        return (invitation with { Mac = HMACSHA256.HashData(Key(code, id, "mac"), invitation.MacBytes()) }, code);
    }

    /// <summary>
    /// Vérifie la réponse avec le code gardé sur le poste de l'administrateur et rend la fiche de l'invité (à publier dans
    /// l'annuaire, puis à ajouter au dossier avec son empreinte complète).
    /// </summary>
    public static IdentityRecord Accept(Invitation invitation, string code, InvitationResponse response, DateTimeOffset now)
    {
        if (response.Format != CurrentFormat) throw new InvalidDataException(T("Format de réponse non pris en charge.", "Unsupported response format."));
        if (response.InvitationId != invitation.Id) throw new InvalidDataException(T("Cette réponse concerne une autre invitation.", "This response belongs to another invitation."));
        if (now > invitation.Expires) throw new InvalidOperationException(T("L'invitation a expiré : envoyez-en une nouvelle.", "The invitation has expired: send a new one."));
        var expected = HMACSHA256.HashData(Key(code, invitation.Id, "reponse"), response.MacBytes());
        if (!CryptographicOperations.FixedTimeEquals(expected, response.Mac))
            throw new UnauthorizedAccessException(T("Réponse non authentifiée : elle n'a pas été faite avec le code de cette invitation. Ne l'acceptez pas.",
                "Unauthenticated response: it was not made with this invitation's code. Do not accept it."));
        if (!OffDomainIdentity.IsKeyId(response.Identity.Sid)) throw new InvalidDataException(T("La réponse ne porte pas une identité sans domaine.", "The response does not carry a no-domain identity."));
        OffDomainIdentity.Verify(response.Identity);
        return response.Identity;
    }

    /// <summary>Âge en dessous duquel un fichier incomplet peut encore être en cours d'écriture ou de copie.</summary>
    private static readonly TimeSpan StillArriving = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Lit et vérifie une réponse déposée dans le dossier partagé. <c>Response</c> : authentique. <c>Refusal</c> : à écarter
    /// (raison). Ni l'un ni l'autre : pas encore lisible (en cours de copie, partage momentanément inaccessible), à reprendre.
    /// </summary>
    public static (InvitationResponse? Response, string? Refusal) ReadDropped(string path, Invitation invitation, string code, DateTimeOffset now)
    {
        try
        {
            var response = InvitationResponse.FromJson(Files.ShareLimits.ReadAllBytes(path, Files.ShareLimits.IdentityRecord + 16 * 1024));
            try { Accept(invitation, code, response, now); }
            catch (UnauthorizedAccessException ex) { return (null, ex.Message); }
            return (response, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, null); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or CryptographicException or ArgumentException or FormatException)
        {
            bool arriving = ex is JsonException && now - File.GetLastWriteTimeUtc(path) < StillArriving;
            return (null, arriving ? null : ex.Message);
        }
    }

    // ---------- Invité ----------

    /// <summary>Ouvre une invitation avec le code reçu à part ; erreur si le code ne correspond pas, si elle est altérée ou expirée.</summary>
    public static OpenedInvitation Open(Invitation invitation, string code, DateTimeOffset now)
    {
        if (invitation.Format != CurrentFormat) throw new InvalidDataException(T("Format d'invitation non pris en charge : mettez Algosafe à jour.", "Unsupported invitation format: update Algosafe."));
        var expected = HMACSHA256.HashData(Key(code, invitation.Id, "mac"), invitation.MacBytes());
        if (!CryptographicOperations.FixedTimeEquals(expected, invitation.Mac))
            throw new UnauthorizedAccessException(T("Le code ne correspond pas à cette invitation (ou l'invitation a été modifiée). Vérifiez le code auprès de la personne qui vous invite.",
                "The code does not match this invitation (or the invitation was altered). Check the code with the person who invites you."));
        if (now > invitation.Expires) throw new InvalidOperationException(T("Cette invitation a expiré : demandez-en une nouvelle.", "This invitation has expired: ask for a new one."));
        var details = JsonSerializer.Deserialize<SealedDetails>(Primitives.Open(Key(code, invitation.Id, "details"), invitation.Sealed, invitation.Id.ToByteArray()), Json.Options)
            ?? throw new InvalidDataException(T("Invitation incomplète.", "Incomplete invitation."));
        return new OpenedInvitation(invitation, details.FolderName, details.Location);
    }

    /// <summary>
    /// Réponse de l'invité : sa fiche publique, sans la copie de secours chiffrée par son code papier (elle reste dans son
    /// propre annuaire et ne voyage pas par e-mail), authentifiée par le code.
    /// </summary>
    public static InvitationResponse Respond(Invitation invitation, string code, IdentityRecord own, DateTimeOffset now)
    {
        Open(invitation, code, now);
        if (!OffDomainIdentity.IsKeyId(own.Sid)) throw new InvalidOperationException(T("Une invitation s'accepte avec une identité sans domaine.", "An invitation is accepted with a no-domain identity."));
        var identity = own with { Backup = null };
        OffDomainIdentity.Verify(identity);
        var response = new InvitationResponse(CurrentFormat, invitation.Id, identity, []);
        return response with { Mac = HMACSHA256.HashData(Key(code, invitation.Id, "reponse"), response.MacBytes()) };
    }
}

/// <summary>
/// Invitations envoyées depuis ce poste, en attente de réponse : l'invitation et son code, protégé par le compte Windows
/// (jamais sur le partage). Une invitation acceptée, annulée ou expirée est effacée : le code ne sert qu'une fois.
/// </summary>
public sealed class PendingInvitations(string directory, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
{
    private sealed record Entry(Invitation Invitation, string Person, byte[] ProtectedCode);

    public sealed record Pending(Invitation Invitation, string Person, string Code);

    public void Save(Invitation invitation, string person, string code)
    {
        Directory.CreateDirectory(directory);
        var entry = new Entry(invitation, person, protect(Encoding.ASCII.GetBytes(InvitationRules.NormalizeCode(code))));
        var path = PathOf(invitation.Id);
        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(entry, Json.Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Invitations en attente (les expirées sont effacées au passage), éventuellement pour un seul dossier.</summary>
    public IReadOnlyList<Pending> All(DateTimeOffset now, Guid? folderId = null)
    {
        if (!Directory.Exists(directory)) return [];
        var list = new List<Pending>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                var e = JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(file), Json.Options);
                if (e is null) continue;
                if (now > e.Invitation.Expires) { File.Delete(file); continue; }
                if (folderId is { } f && e.Invitation.FolderId != f) continue;
                list.Add(new Pending(e.Invitation, e.Person, Encoding.ASCII.GetString(unprotect(e.ProtectedCode))));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or CryptographicException) { }
        }
        return list.OrderBy(p => p.Invitation.Expires).ToList();
    }

    public Pending? Find(Guid id, DateTimeOffset now) => All(now).FirstOrDefault(p => p.Invitation.Id == id);

    public void Remove(Guid id)
    {
        var path = PathOf(id);
        if (File.Exists(path)) File.Delete(path);
    }

    private string PathOf(Guid id) => Path.Combine(directory, id.ToString("N") + ".json");
}
