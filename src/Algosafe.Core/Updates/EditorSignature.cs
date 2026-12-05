using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Updates;

/// <summary>Clé de sécurité de l'éditeur (YubiKey) enregistrée sur la page de signature : identifiant WebAuthn et clé publique P-256.</summary>
public sealed record EditorKey(string Name, byte[] CredentialId, byte[] PublicKey)
{
    public byte[] Fingerprint => SigningPublicKey.FingerprintOf(PublicKey);
}

/// <summary>
/// Clés de l'éditeur épinglées dans l'agent (fichier <c>editeur-webauthn.json</c> intégré à la compilation) et origine de
/// la page de signature. Deux clés (principale et secours) : la clé restante signe la version qui remplace une clé perdue.
/// </summary>
public sealed record EditorKeys(string RpId, string Origin, IReadOnlyList<EditorKey> Keys)
{
    public const string FileName = "editeur-webauthn.json";

    /// <summary>
    /// Clés épinglées à la compilation dans le noyau (même fichier que l'agent, lié par Algosafe.Core.csproj) : servent aux
    /// licences, vérifiées aussi par l'outil en ligne de commande et l'application Android. Null tant qu'aucune clé n'y figure.
    /// </summary>
    public static EditorKeys? Pinned => _pinned.Value;

    private static readonly Lazy<EditorKeys?> _pinned = new(() =>
    {
        using var s = typeof(EditorKeys).Assembly.GetManifestResourceStream(FileName);
        if (s is null) return null;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return Parse(m.ToArray());
    });

    /// <summary>Lit le fichier épinglé (identifiants en base64url, clés publiques SubjectPublicKeyInfo en base64). Null s'il ne contient aucune clé.</summary>
    public static EditorKeys? Parse(ReadOnlySpan<byte> json)
    {
        using var doc = JsonDocument.Parse(json.ToArray());
        var root = doc.RootElement;
        var rpId = root.GetProperty("rpId").GetString() ?? "";
        var origin = root.GetProperty("origin").GetString() ?? "";
        if (rpId == "" || origin != "https://" + rpId)
            throw new InvalidDataException(T("Clés de l'éditeur : origine de la page de signature invalide.", "Publisher keys: invalid signing page origin."));
        var keys = new List<EditorKey>();
        if (root.TryGetProperty("keys", out var list))
            foreach (var k in list.EnumerateArray())
            {
                var key = new EditorKey(k.GetProperty("name").GetString() ?? "",
                    Base64Url.Decode(k.GetProperty("credentialId").GetString()),
                    Convert.FromBase64String(k.GetProperty("publicKey").GetString() ?? ""));
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(key.PublicKey, out _);
                if (ecdsa.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
                    throw new InvalidDataException(T("Clés de l'éditeur : seules les clés P-256 sont admises.", "Publisher keys: only P-256 keys are allowed."));
                keys.Add(key);
            }
        return keys.Count == 0 ? null : new EditorKeys(rpId, origin, keys);
    }
}

/// <summary>
/// Signature d'une version par l'éditeur, faite avec sa clé de sécurité sur la page de signature (WebAuthn) : assertion
/// dont le défi est l'empreinte du <c>manifeste.json</c> produit par la CI, octet pour octet. Fichier
/// <c>signature-editeur.json</c>, joint à la version sur GitHub puis déposé sur le partage à côté du manifeste de la CI.
/// <para>
/// L'agent vérifie : clé épinglée, type « webauthn.get », défi, origine exacte de la page, empreinte du rpId, présence
/// de l'utilisateur (toucher) et vérification de l'utilisateur (code PIN de la clé), puis la signature ECDSA sur
/// authenticatorData ‖ SHA-256(clientDataJSON). La clé privée ne quitte jamais la clé de sécurité.
/// </para>
/// </summary>
public sealed record EditorSignature(string Version, byte[] CredentialId, byte[] AuthenticatorData, byte[] ClientDataJson, byte[] Signature)
{
    public const string FileName = "signature-editeur.json";
    /// <summary>Manifeste de la CI, octet pour octet, déposé sur le partage à côté du manifeste de l'installateur.</summary>
    public const string CiManifestFile = "manifeste-ci.json";
    public const int Format = 1;

    private static readonly byte[] Domain = "ALGS-mise-a-jour-webauthn-v1\0"u8.ToArray();

    /// <summary>Défi WebAuthn : SHA-256("ALGS-mise-a-jour-webauthn-v1" ‖ 0 ‖ octets du manifeste). Calculé de même par la page.</summary>
    public static byte[] Challenge(ReadOnlySpan<byte> rawManifest)
    {
        var data = new byte[Domain.Length + rawManifest.Length];
        Domain.CopyTo(data, 0);
        rawManifest.CopyTo(data.AsSpan(Domain.Length));
        return SHA256.HashData(data);
    }

    public static EditorSignature Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            var r = doc.RootElement;
            if (r.GetProperty("format").GetInt32() != Format) throw new InvalidDataException(T("Signature de l'éditeur : format inconnu.", "Publisher signature: unknown format."));
            return new EditorSignature(r.GetProperty("version").GetString() ?? "",
                Base64Url.Decode(r.GetProperty("credentialId").GetString()),
                Base64Url.Decode(r.GetProperty("authenticatorData").GetString()),
                Base64Url.Decode(r.GetProperty("clientDataJSON").GetString()),
                Base64Url.Decode(r.GetProperty("signature").GetString()));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException(T("Signature de l'éditeur illisible.", "Unreadable publisher signature."), ex);
        }
    }

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
    {
        ["format"] = Format,
        ["version"] = Version,
        ["credentialId"] = Base64Url.Encode(CredentialId),
        ["authenticatorData"] = Base64Url.Encode(AuthenticatorData),
        ["clientDataJSON"] = Base64Url.Encode(ClientDataJson),
        ["signature"] = Base64Url.Encode(Signature),
    }, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>
    /// Problème de la signature de l'éditeur pour ce manifeste de la CI (octets exacts) ; null si elle est valide.
    /// Le manifeste doit aussi être cohérent (produit, numéro, noms de fichiers).
    /// </summary>
    public static string? Problem(EditorKeys keys, ReadOnlySpan<byte> rawManifest, EditorSignature sig)
    {
        UpdateManifest manifest;
        try { manifest = UpdateManifest.FromJson(rawManifest.ToArray()); }
        catch (JsonException) { return T("manifeste de la CI illisible", "unreadable CI manifest"); }
        if (Updater.ContentProblem(manifest) is { } content) return content;
        if (sig.Version != manifest.Version) return T("la signature de l'éditeur porte un autre numéro de version", "the publisher signature is for another version number");
        return AssertionProblem(keys, Challenge(rawManifest), sig.CredentialId, sig.AuthenticatorData, sig.ClientDataJson, sig.Signature,
            T("la signature de l'éditeur porte sur un autre manifeste", "the publisher signature is for another manifest"));
    }

    /// <summary>
    /// Vérifie une assertion WebAuthn de l'éditeur pour un défi donné (mises à jour, licences) : clé épinglée, type,
    /// défi, origine exacte, empreinte du rpId, toucher et code PIN, signature ECDSA. Null si elle est valide.
    /// </summary>
    public static string? AssertionProblem(EditorKeys keys, byte[] challenge, byte[] credentialId, byte[] authenticatorData, byte[] clientDataJson,
        byte[] signature, string otherChallenge)
    {
        var key = keys.Keys.FirstOrDefault(k => k.CredentialId.AsSpan().SequenceEqual(credentialId));
        if (key is null) return T("clé de sécurité de l'éditeur inconnue (non épinglée dans cet agent)", "unknown publisher security key (not pinned in this agent)");

        // clientDataJSON : type, défi, origine.
        try
        {
            using var doc = JsonDocument.Parse(clientDataJson);
            var c = doc.RootElement;
            if (c.GetProperty("type").GetString() != "webauthn.get") return T("signature de l'éditeur : type inattendu", "publisher signature: unexpected type");
            if (!Base64Url.Decode(c.GetProperty("challenge").GetString()).AsSpan().SequenceEqual(challenge))
                return otherChallenge;
            if (c.GetProperty("origin").GetString() != keys.Origin) return T("signature de l'éditeur faite depuis une autre page que la page de signature", "publisher signature made from another page than the signing page");
            if (c.TryGetProperty("crossOrigin", out var cross) && cross.ValueKind == JsonValueKind.True) return T("signature de l'éditeur faite depuis une page intégrée", "publisher signature made from an embedded page");
            if (c.TryGetProperty("topOrigin", out _)) return T("signature de l'éditeur faite depuis une page intégrée", "publisher signature made from an embedded page");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            return T("signature de l'éditeur : données du navigateur illisibles", "publisher signature: unreadable browser data");
        }

        // authenticatorData : empreinte du rpId (32 octets), indicateurs, compteur (4 octets).
        var auth = authenticatorData;
        if (auth.Length < 37) return T("signature de l'éditeur : données de la clé trop courtes", "publisher signature: key data too short");
        if (!auth.AsSpan(0, 32).SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(keys.RpId)))) return T("signature de l'éditeur faite pour un autre site", "publisher signature made for another site");
        const byte UserPresent = 0x01, UserVerified = 0x04;
        if ((auth[32] & UserPresent) == 0) return T("signature de l'éditeur sans toucher de la clé", "publisher signature without touching the key");
        if ((auth[32] & UserVerified) == 0) return T("signature de l'éditeur sans code PIN de la clé", "publisher signature without the key's PIN");

        var signed = new byte[auth.Length + 32];
        auth.CopyTo(signed, 0);
        SHA256.HashData(clientDataJson).CopyTo(signed, auth.Length);
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(key.PublicKey, out _);
            if (!ecdsa.VerifyData(signed, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                return T("signature de l'éditeur invalide", "invalid publisher signature");
        }
        catch (CryptographicException) { return T("signature de l'éditeur invalide", "invalid publisher signature"); }
        return null;
    }
}

/// <summary>Preuve de l'éditeur pour une version : manifeste de la CI (octets exacts) et signature WebAuthn de ce manifeste.</summary>
public sealed record EditorProof(byte[] RawManifest, byte[] SignatureJson)
{
    /// <summary>Problème de la preuve pour <paramref name="manifest"/> (manifeste de l'installateur ou de la CI) ; null si elle est valide.</summary>
    public string? Problem(EditorKeys keys, UpdateManifest manifest)
    {
        EditorSignature sig;
        try { sig = EditorSignature.Parse(SignatureJson); }
        catch (InvalidDataException ex) { return ex.Message; }
        if (EditorSignature.Problem(keys, RawManifest, sig) is { } p) return p;
        return Updater.SameContent(UpdateManifest.FromJson(RawManifest), manifest) ? null
            : T("la version signée par l'éditeur ne porte pas les mêmes fichiers", "the version signed by the publisher does not list the same files");
    }
}

/// <summary>Base64 « url » sans remplissage, comme le renvoient WebAuthn et la page de signature.</summary>
public static class Base64Url
{
    public static string Encode(ReadOnlySpan<byte> data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string? s)
    {
        if (string.IsNullOrEmpty(s)) throw new FormatException(T("Valeur base64url vide.", "Empty base64url value."));
        var b = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b.PadRight(b.Length + (4 - b.Length % 4) % 4, '='));
    }
}
