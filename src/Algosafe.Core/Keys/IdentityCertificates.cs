using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Fleet;
using Algosafe.Core.Services;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Certificat d'identité (0.43.0) : un installateur du parc ou un responsable a vérifié une fois, de vive voix, que la clé
/// de signature <see cref="KeyFingerprint"/> est bien celle de <see cref="Sid"/>. Les autres membres du parc l'ajoutent
/// ensuite à leurs dossiers sans redemander son empreinte. Rangé dans <c>&lt;annuaire&gt;/certifications</c>.
/// <para>
/// Le certificat ne vaut que pour cette clé : une clé changée (fiche recréée, autre poste sans domaine, clé glissée dans
/// l'annuaire) n'est plus certifiée. Il ne vaut que tant que son auteur est installateur dans les réglages du parc épinglés,
/// ou responsable de la personne dans la liste des services épinglée (voir <see cref="CertificationTrust"/>).
/// </para>
/// </summary>
public sealed record IdentityCertificate(
    int Format,
    string Sid,
    byte[] KeyFingerprint,
    string CertifierSid,
    byte[] CertifierKey,
    DateTimeOffset Timestamp,
    byte[] Signature)
{
    public const int CurrentFormat = 1;

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json.Options);
    public byte[] SignedBytes() => Primitives.Concat("ALGS-certification-v1"u8.ToArray(), (this with { Signature = [] }).ToJson());
    public bool SignatureValid() => Format == CurrentFormat && SigningPublicKey.Verify(CertifierKey, SignedBytes(), Signature);
    public bool Covers(byte[] publicKey) => KeyFingerprint.AsSpan().SequenceEqual(SigningPublicKey.FingerprintOf(publicKey));
}

/// <summary>
/// Qui peut certifier qui, d'après les réglages du parc et la liste des services ÉPINGLÉS sur ce poste : un installateur
/// certifie tout le monde ; le responsable des services aussi ; un responsable de pôle, les membres et responsables des
/// services de son pôle ; un responsable de service, les membres de son service. Un rôle retiré retire ses certificats.
/// </summary>
public sealed class CertificationTrust(FleetRecord? fleet, ServiceListRecord? services)
{
    public static readonly CertificationTrust None = new(null, null);

    public bool IsEmpty => fleet is null && services is null;

    /// <summary>Rôle qui permet à <paramref name="certifierSid"/> (clé <paramref name="certifierKey"/>) de certifier <paramref name="sid"/>, ou null.</summary>
    public string? RoleFor(string certifierSid, byte[] certifierKey, string sid)
    {
        bool Same(byte[] k) => k.AsSpan().SequenceEqual(certifierKey);
        if (fleet?.Installer(certifierSid) is { } installer && Same(installer.SigningKey)) return T("installateur du parc", "fleet installer");
        if (services is null) return null;
        if (services.PoleSid == certifierSid && Same(services.PoleSigningKey)) return T("responsable des services", "head of departments");
        // Un responsable de pôle ou de service ne certifie pas quelqu'un qui a lui-même un rôle (installateur, responsable) :
        // il pourrait l'inscrire dans son service puis certifier une fausse clé à son nom (revue du 12/12, M2).
        if (HoldsRole(sid)) return null;
        foreach (var s in services.Services.Where(s => s.CadreSid == sid || s.Members.Contains(sid)))
        {
            if (s.CadreSid == certifierSid && Same(s.CadreSigningKey) && s.CadreSid != sid) return T($"responsable du service {s.Name}", $"manager of the {s.Name} department");
            if (s.Pole is { } pole && services.PoleList.FirstOrDefault(p => p.Name == pole) is { } p && p.CadreSid == certifierSid && Same(p.CadreSigningKey))
                return T($"responsable du pôle {p.Name}", $"manager of the {p.Name} division");
        }
        return null;
    }

    /// <summary><paramref name="sid"/> est-il installateur ou responsable (services, pôle, service) ?</summary>
    private bool HoldsRole(string sid) =>
        fleet?.Installer(sid) is not null
        || services is not null && (services.PoleSid == sid || services.PoleList.Any(p => p.CadreSid == sid) || services.Services.Any(s => s.CadreSid == sid));

    /// <summary>Le compte courant (clé <paramref name="myKey"/>) peut-il certifier <paramref name="sid"/> ?</summary>
    public bool CanCertify(string mySid, byte[] myKey, string sid) => mySid != sid && RoleFor(mySid, myKey, sid) is not null;

    /// <summary>Le compte courant peut-il certifier au moins quelqu'un (installateur ou responsable) ?</summary>
    public bool IsCertifier(string mySid, byte[] myKey)
    {
        bool Same(byte[] k) => k.AsSpan().SequenceEqual(myKey);
        if (fleet?.Installer(mySid) is { } i && Same(i.SigningKey)) return true;
        if (services is null) return false;
        return (services.PoleSid == mySid && Same(services.PoleSigningKey))
            || services.PoleList.Any(p => p.CadreSid == mySid && Same(p.CadreSigningKey))
            || services.Services.Any(s => s.CadreSid == mySid && Same(s.CadreSigningKey));
    }
}

/// <summary>Certificats d'identité d'un annuaire : un fichier par personne et par certificateur.</summary>
public sealed class CertificateStore(string directory)
{
    public const string FolderName = "certifications";
    public string Directory { get; } = directory;

    /// <summary>Certificats rangés à côté des fiches de l'annuaire.</summary>
    public static CertificateStore For(IdentityStore identities) => new(Path.Combine(identities.Directory, FolderName));

    private static string Check(string sid) =>
        sid.Length is 0 or > 200 || sid.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-'))
            ? throw new ArgumentException(T("Identifiant invalide.", "Invalid identifier."), nameof(sid)) : sid;

    private string PathFor(string sid, string certifierSid) => Path.Combine(Directory, Check(sid) + "." + Check(certifierSid) + ".json");

    /// <summary>Signe et dépose le certificat de la clé <paramref name="publicKey"/> de <paramref name="sid"/>.</summary>
    public IdentityCertificate Certify(string sid, byte[] publicKey, SigningKey key, string certifierSid, DateTimeOffset now)
    {
        if (sid == certifierSid) throw new InvalidOperationException(T("On ne certifie pas sa propre identité.", "You cannot certify your own identity."));
        var unsigned = new IdentityCertificate(IdentityCertificate.CurrentFormat, sid, SigningPublicKey.FingerprintOf(publicKey), certifierSid, key.PublicKey, now, []);
        var cert = unsigned with { Signature = key.Sign(unsigned.SignedBytes()) };
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathFor(sid, certifierSid);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, cert.ToJson());
        File.Move(tmp, path, overwrite: true);
        return cert;
    }

    /// <summary>Retire le certificat déposé par <paramref name="certifierSid"/> pour <paramref name="sid"/>.</summary>
    public bool Withdraw(string sid, string certifierSid)
    {
        var path = PathFor(sid, certifierSid);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    /// <summary>Certificats de <paramref name="sid"/> dont la signature est valide (les autres sont ignorés).</summary>
    public IReadOnlyList<IdentityCertificate> Find(string sid)
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var list = new List<IdentityCertificate>();
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, Check(sid) + ".*.json"))
        {
            try
            {
                var cert = JsonSerializer.Deserialize<IdentityCertificate>(Files.ShareLimits.ReadAllBytes(file, Files.ShareLimits.IdentityRecord), Json.Options);
                if (cert is null || cert.Sid != sid || Path.GetFileName(file) != sid + "." + cert.CertifierSid + ".json" || !cert.SignatureValid()) continue;
                list.Add(cert);
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or CryptographicException or IOException or ArgumentException or NotSupportedException) { }
        }
        return list;
    }

    /// <summary>
    /// Certificat valide de la clé <paramref name="publicKey"/> de <paramref name="sid"/>, par quelqu'un que
    /// <paramref name="trust"/> reconnaît (avec son rôle), ou null.
    /// </summary>
    public (IdentityCertificate Certificate, string Role)? Valid(string sid, byte[]? publicKey, CertificationTrust trust)
    {
        if (publicKey is null || trust.IsEmpty) return null;
        foreach (var cert in Find(sid).Where(c => c.Covers(publicKey)).OrderByDescending(c => c.Timestamp))
            if (trust.RoleFor(cert.CertifierSid, cert.CertifierKey, sid) is { } role) return (cert, role);
        return null;
    }
}
