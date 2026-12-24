using System.Security.Cryptography;
using System.Text;
using Algosafe.Core.Licensing;
using Algosafe.Core.Updates;

namespace Algosafe.Tests;

public class LicenceTests
{
    private const string RpId = "signature.example";
    private static readonly DateOnly Today = new(2026, 12, 5);

    private sealed class FakeKey : IDisposable
    {
        public readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public readonly byte[] CredentialId = RandomNumberGenerator.GetBytes(64);
        public EditorKeys Keys => new(RpId, "https://" + RpId, [new EditorKey("YubiKey", CredentialId, Key.ExportSubjectPublicKeyInfo())]);

        /// <summary>Fichier de licence signé comme par la page de signature (défi propre aux licences par défaut).</summary>
        public byte[] Sign(byte[] rawTerms, byte[]? challenge = null, byte flags = 0x05)
        {
            var auth = new byte[37];
            SHA256.HashData(Encoding.UTF8.GetBytes(RpId)).CopyTo(auth, 0);
            auth[32] = flags;
            var clientData = Encoding.UTF8.GetBytes($$"""{"type":"webauthn.get","challenge":"{{Base64Url.Encode(challenge ?? LicenceFile.Challenge(rawTerms))}}","origin":"https://{{RpId}}","crossOrigin":false}""");
            var sig = Key.SignData(auth.Concat(SHA256.HashData(clientData)).ToArray(), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            return new LicenceFile(rawTerms, CredentialId, auth, clientData, sig).ToJson();
        }

        public void Dispose() => Key.Dispose();
    }

    private static LicenceTerms Terms(string kind = LicenceTerms.Free, DateOnly? expires = null, params string[] apps) =>
        new("etab-1", "Établissement d'essai", kind, 20, Today, expires, apps.Length == 0 ? [LicenceTerms.Windows, LicenceTerms.Android] : apps, "");

    [Fact]
    public void FreeLicenceSignedByThePublisherIsValidOffline()
    {
        using var key = new FakeKey();
        var file = key.Sign(Terms().ToJson());
        var status = Licences.Check(key.Keys, file, LicenceTerms.Android, Today);
        Assert.True(status.Valid, status.Problem);
        Assert.True(status.Terms!.IsFree);
        Assert.Equal(20, status.Terms.Seats);
        Assert.Null(status.Terms.Expires);
        Assert.StartsWith("Enregistré", status.Describe().Replace("Registered", "Enregistré"));
        Assert.Equal("YubiKey", status.SignedBy);
        var details = string.Join("\n", status.Details());
        Assert.Contains("YubiKey", details);
        Assert.Contains("20", details);
        Assert.Contains("Android", details);
    }

    [Fact]
    public void ForeignKeyNamesNoSigner()
    {
        using var key = new FakeKey();
        using var other = new FakeKey();
        var status = Licences.Check(key.Keys, other.Sign(Terms().ToJson()), LicenceTerms.Windows, Today);
        Assert.False(status.Valid);
        Assert.Null(status.SignedBy);
    }

    [Fact]
    public void ExpiredOtherAppOrForeignKeyIsRefused()
    {
        using var key = new FakeKey();
        using var other = new FakeKey();
        Assert.False(Licences.Check(key.Keys, key.Sign(Terms(expires: Today.AddDays(-1)).ToJson()), LicenceTerms.Windows, Today).Valid);
        Assert.True(Licences.Check(key.Keys, key.Sign(Terms(expires: Today).ToJson()), LicenceTerms.Windows, Today).Valid);
        Assert.False(Licences.Check(key.Keys, key.Sign(Terms(apps: [LicenceTerms.Windows]).ToJson()), LicenceTerms.Android, Today).Valid);
        Assert.False(Licences.Check(key.Keys, other.Sign(Terms().ToJson()), LicenceTerms.Windows, Today).Valid);
        Assert.False(Licences.Check(null, key.Sign(Terms().ToJson()), LicenceTerms.Windows, Today).Valid);
        Assert.False(Licences.Check(key.Keys, key.Sign(Terms().ToJson(), flags: 0x01), LicenceTerms.Windows, Today).Valid); // sans code PIN
    }

    [Fact]
    public void ChangedTermsOrUpdateSignatureDoNotPassAsLicence()
    {
        using var key = new FakeKey();
        var raw = Terms().ToJson();
        // Signature valide, mais conditions modifiées après coup (20 → 2000 postes).
        var signed = LicenceFile.Parse(key.Sign(raw));
        var tampered = signed with { RawTerms = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(raw).Replace("\"seats\":20", "\"seats\":2000")) };
        Assert.False(Licences.Check(key.Keys, tampered.ToJson(), LicenceTerms.Windows, Today).Valid);
        // Assertion faite pour une mise à jour (autre préfixe de défi) : refusée comme licence.
        Assert.False(Licences.Check(key.Keys, key.Sign(raw, challenge: EditorSignature.Challenge(raw)), LicenceTerms.Windows, Today).Valid);
    }

    [Fact]
    public void PublishPutsTheLicenceOnTheShareOnce()
    {
        using var key = new FakeKey();
        using var other = new FakeKey();
        var dir = Directory.CreateTempSubdirectory("partage").FullName;
        var src = Path.Combine(dir, "recue.algosafe-licence");
        File.WriteAllBytes(src, key.Sign(Terms().ToJson()));
        var share = Directory.CreateDirectory(Path.Combine(dir, "partage")).FullName;
        var first = Licences.Publish(src, share, key.Keys, LicenceTerms.Windows, Today);
        Assert.Equal(Path.Combine(share, LicenceFile.SharedName), first);
        Assert.Equal(first, Licences.Publish(src, share, key.Keys, LicenceTerms.Windows, Today));
        // Une autre licence ne remplace pas la première.
        var src2 = Path.Combine(dir, "autre.algosafe-licence");
        File.WriteAllBytes(src2, key.Sign(Terms(LicenceTerms.Paid).ToJson()));
        var second = Licences.Publish(src2, share, key.Keys, LicenceTerms.Windows, Today);
        Assert.NotEqual(first, second);
        Assert.True(File.Exists(first) && File.Exists(second));
        Assert.True(Licences.Find(key.Keys, LicenceTerms.Windows, Today, [share]).Valid);
        // Licence non signée par l'éditeur : refusée, rien d'écrit.
        var bad = Path.Combine(dir, "fausse.algosafe-licence");
        File.WriteAllBytes(bad, other.Sign(Terms().ToJson()));
        Assert.Throws<InvalidDataException>(() => Licences.Publish(bad, share, key.Keys, LicenceTerms.Windows, Today));
        Assert.Equal(2, Directory.GetFiles(share).Length);
    }

    [Fact]
    public void FindPrefersAValidLicenceAndIgnoresJunk()
    {
        using var key = new FakeKey();
        var dir = Directory.CreateTempSubdirectory("licences").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "abime" + LicenceFile.Extension), "pas du json");
            File.WriteAllBytes(Path.Combine(dir, "vieille" + LicenceFile.Extension), key.Sign(Terms(expires: Today.AddYears(-1)).ToJson()));
            File.WriteAllBytes(Path.Combine(dir, LicenceFile.SharedName), key.Sign(Terms(LicenceTerms.Paid, Today.AddYears(1)).ToJson()));
            var found = Licences.Find(key.Keys, LicenceTerms.Windows, Today, [dir]);
            Assert.True(found.Valid, found.Problem);
            Assert.Equal(LicenceTerms.Paid, found.Terms!.Kind);
            Assert.False(Licences.Find(key.Keys, LicenceTerms.Windows, Today, [Path.Combine(dir, "absent")]).Valid);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void FindPrefersTheLicenseeRequiredByTheFleetThenTheMostSeats()
    {
        using var key = new FakeKey();
        var dir = Directory.CreateTempSubdirectory("licences").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "a" + LicenceFile.Extension), key.Sign((Terms() with { Licensee = "Autre" }).ToJson())); // sans fin
            File.WriteAllBytes(Path.Combine(dir, "b" + LicenceFile.Extension), key.Sign(Terms(expires: Today.AddYears(1)).ToJson()));
            File.WriteAllBytes(Path.Combine(dir, "c" + LicenceFile.Extension), key.Sign((Terms(expires: Today.AddYears(1)) with { Seats = 0 }).ToJson()));
            Assert.Equal("Autre", Licences.Find(key.Keys, LicenceTerms.Windows, Today, [dir]).Terms!.Licensee);
            var required = Licences.Find(key.Keys, LicenceTerms.Windows, Today, [dir], "établissement d'essai").Terms!;
            Assert.Equal(("Établissement d'essai", 0), (required.Licensee, required.Seats));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void DatesDoNotDependOnTheRegionalCalendar()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("th-TH"); // calendrier bouddhique
            var t = Terms(expires: new DateOnly(2027, 12, 31));
            Assert.Contains("2027-12-31", Encoding.UTF8.GetString(t.ToJson()));
            Assert.Equal(t.Expires, LicenceTerms.Parse(t.ToJson()).Expires);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void LicenseeMatchIgnoresCaseAndSpaces()
    {
        Assert.True(Terms().IsFor("  établissement D'ESSAI "));
        Assert.False(Terms().IsFor("Autre établissement"));
    }

    [Fact]
    public void TermsRoundTripAndRejectUnknownValues()
    {
        var t = Terms(LicenceTerms.Paid, new DateOnly(2027, 12, 31));
        var back = LicenceTerms.Parse(t.ToJson());
        Assert.Equal(t.Licensee, back.Licensee);
        Assert.Equal(t.Expires, back.Expires);
        Assert.Equal(t.Apps, back.Apps);
        Assert.Throws<InvalidDataException>(() => LicenceTerms.Parse(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(t.ToJson()).Replace("payante", "illimitee"))));
        Assert.Throws<InvalidDataException>(() => LicenceTerms.Parse("""{"format":2}"""u8));
    }
}

public class SeatTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    private static LicenceTerms Terms(int seats, string licensee = "Établissement d'essai") =>
        new(Guid.NewGuid().ToString(), licensee, LicenceTerms.Paid, seats, new DateOnly(2026, 12, 1), null, [LicenceTerms.Windows], "");

    private static void Seen(string parent, string id, DateTimeOffset when)
    {
        var file = Path.Combine(parent, Algosafe.Core.Fleet.Presence.DirectoryName, id + ".json");
        if (File.Exists(file)) File.Delete(file); // Publish ne réécrit pas une fiche récente
        Algosafe.Core.Fleet.Presence.Publish(parent, new Algosafe.Core.Fleet.PresenceRecord(1, id, "0.29.0", null, [], when));
    }

    [Fact]
    public void NewDeviceBeyondTheSeatsIsBlockedAndAdmittedOnesStay()
    {
        var root = Directory.CreateTempSubdirectory("places").FullName;
        var admissions = Path.Combine(root, "places.txt");
        try
        {
            Seen(root, "POSTE-A", Now);
            Seen(root, "POSTE-B", Now);
            Seen(root, "VIEUX", Now.AddDays(-120)); // plus compté
            var terms = Terms(3);
            Assert.True(Seats.Check(terms, "POSTE-C", [root], Now, admissions).Admitted); // 2 autres < 3
            Seen(root, "POSTE-C", Now);
            var d = Seats.Check(terms, "POSTE-D", [root], Now, admissions);
            Assert.True(d.Blocked);
            Assert.Equal(4, d.Active);
            Assert.Contains("lecture seule", d.Describe().Replace("read-only", "lecture seule"));
            // Un poste admis le reste, même au renouvellement (nouvelle licence, même titulaire).
            Assert.True(Seats.Check(Terms(3), "POSTE-C", [root], Now, admissions).Admitted);
            // Une place libérée (poste parti depuis 90 jours) admet le nouveau poste.
            Seen(root, "POSTE-A", Now.AddDays(-91));
            Assert.True(Seats.Check(terms, "POSTE-D", [root], Now, admissions).Admitted);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void NoLicenceOrUnlimitedSeatsNeverBlocks()
    {
        var root = Directory.CreateTempSubdirectory("places").FullName;
        try
        {
            for (var i = 0; i < 5; i++) Seen(root, "P" + i, Now);
            Assert.True(Seats.Check(null, "X", [root], Now, Path.Combine(root, "a.txt")).Admitted);
            Assert.True(Seats.Check(Terms(0), "X", [root], Now, Path.Combine(root, "a.txt")).Admitted);
            Assert.Equal("", Seats.Check(Terms(0), "X", [root], Now, Path.Combine(root, "a.txt")).Describe());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void NobodyIsAdmittedWhileTheShareIsUnreachable()
    {
        var root = Directory.CreateTempSubdirectory("places").FullName;
        var admissions = Path.Combine(root, "places.txt");
        try
        {
            Seen(root, "POSTE-A", Now);
            var offline = Seats.Check(Terms(1), "POSTE-B", [Path.Combine(root, "absent")], Now, admissions);
            Assert.False(offline.Known);
            Assert.False(offline.Blocked);
            Assert.False(File.Exists(admissions)); // rien de noté
            Assert.True(Seats.Check(Terms(1), "POSTE-B", [root], Now, admissions).Blocked);
        }
        finally { Directory.Delete(root, true); }
    }
}
