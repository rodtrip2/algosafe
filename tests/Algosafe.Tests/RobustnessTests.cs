using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Algosafe.Core.Fleet;
using Algosafe.Core.Invitations;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using Algosafe.Core.Sync;
using Algosafe.Core.Updates;

namespace Algosafe.Tests;

/// <summary>
/// Essais de robustesse (revue du 12/12) : tout ce qui est lu sur le partage peut avoir été abîmé ou fabriqué. Des fichiers
/// altérés au hasard (octet changé, tronqué, rallongé, remplacé par du bruit) doivent être refusés avec une erreur de
/// données, jamais acceptés et jamais faire planter l'agent par une erreur de programmation (NullReference, index…).
/// Graine fixe : un échec se rejoue à l'identique.
/// </summary>
public sealed class RobustnessTests : IDisposable
{
    private const int Rounds = 150;
    private readonly string _dir = TestData.TempDir();
    private readonly User _claire = new("S-1-5-21-9-9-9-1001");
    private readonly User _marc = new("S-1-5-21-9-9-9-1002");
    private readonly SecureFolder _claireFolder;
    private readonly SecureFolder _marcFolder;

    public RobustnessTests()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Robustesse");
        var journal = FolderJournal.Create(_dir, record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Writer, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        _claireFolder = new SecureFolder(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(journal.Current, _claire.Protector), _claire.Key, _claire.Sid);
        _marcFolder = new SecureFolder(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(journal.Current, _marc.Protector), _marc.Key, _marc.Sid);
    }

    public void Dispose()
    {
        _claireFolder.Dispose();
        _marcFolder.Dispose();
        _claire.Dispose();
        _marc.Dispose();
    }

    /// <summary>Erreurs attendues pour des données abîmées ou fabriquées (même liste que le moteur de synchronisation).</summary>
    private static bool IsDataError(Exception ex) =>
        ex is UnauthorizedAccessException or InvalidDataException or CryptographicException or EndOfStreamException
            or ArgumentException or JsonException or FormatException or NotSupportedException;

    /// <summary>Altération au hasard : octet inversé, plusieurs octets, troncature, ajout, ou bruit complet.</summary>
    private static byte[] Mutate(byte[] original, Random rng)
    {
        var x = (byte[])original.Clone();
        switch (rng.Next(6))
        {
            case 0:
                x[rng.Next(x.Length)] ^= (byte)(1 << rng.Next(8));
                return x;
            case 1:
                for (int i = 0, n = 1 + rng.Next(8); i < n; i++) x[rng.Next(x.Length)] = (byte)rng.Next(256);
                return x;
            case 2:
                return x[..rng.Next(x.Length)];
            case 3:
                var extra = new byte[1 + rng.Next(64)];
                rng.NextBytes(extra);
                return [.. x, .. extra];
            case 4:
                var noise = new byte[rng.Next(1, 2 * x.Length)];
                rng.NextBytes(noise);
                return noise;
            default:
                // Changement d'un caractère « significatif » d'un texte JSON (chiffre, lettre, guillemet).
                var at = rng.Next(x.Length);
                x[at] = x[at] switch { >= (byte)'0' and <= (byte)'8' => (byte)(x[at] + 1), (byte)'9' => (byte)'0', (byte)'"' => (byte)'\'', _ => (byte)(x[at] ^ 0x20) };
                return x;
        }
    }

    [Fact]
    public void AlteredEncryptedFilesAreRefusedWithADataError()
    {
        var content = new byte[200_000];
        new Random(1).NextBytes(content);
        var entry = _claireFolder.Write("Planning.bin", new MemoryStream(content), DateTimeOffset.UtcNow);
        var original = File.ReadAllBytes(entry.SecPath);
        var rng = new Random(12);
        for (int round = 0; round < Rounds; round++)
        {
            var altered = Mutate(original, rng);
            if (altered.AsSpan().SequenceEqual(original)) continue;
            File.WriteAllBytes(entry.SecPath, altered);
            var output = new MemoryStream();
            try
            {
                _marcFolder.DecryptTo(entry.FileId, output);
            }
            catch (Exception ex) when (IsDataError(ex)) { continue; }
            catch (Exception ex) { Assert.Fail($"Tour {round} : erreur inattendue {ex.GetType().Name} : {ex.Message}"); }
            Assert.Fail($"Tour {round} : fichier altéré accepté ({altered.Length} octets au lieu de {original.Length}).");
        }
    }

    [Fact]
    public void AlteredJournalEntriesAreNeverAcceptedAsADifferentHistory()
    {
        var path = Directory.GetFiles(FolderJournal.JournalDirectory(_dir), "*.json").Order().Last();
        var original = File.ReadAllBytes(path);
        var expected = FolderJournal.Load(_dir).Current.Hash();
        var rng = new Random(34);
        for (int round = 0; round < Rounds; round++)
        {
            var altered = Mutate(original, rng);
            File.WriteAllBytes(path, altered);
            try
            {
                var loaded = FolderJournal.Load(_dir);
                // Seule une modification sans effet (espaces, par exemple) peut être relue : l'historique reste le même.
                Assert.Equal(expected, loaded.Current.Hash());
            }
            catch (Exception ex) when (IsDataError(ex)) { }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { Assert.Fail($"Tour {round} : erreur inattendue {ex.GetType().Name} : {ex.Message}"); }
        }
        File.WriteAllBytes(path, original);
        Assert.Equal(expected, FolderJournal.Load(_dir).Current.Hash());
    }

    /// <summary>Lecteurs des petits fichiers JSON du partage ou reçus par messagerie : erreur de données ou objet lu, jamais de plantage.</summary>
    public static TheoryData<string> Readers => ["journal", "manifeste", "invitation", "reponse", "parc", "services", "avis"];

    [Theory]
    [MemberData(nameof(Readers))]
    public void ReadersOnlyFailWithDataErrors(string reader)
    {
        Func<byte[], object> read = reader switch
        {
            "journal" => b => FolderKeyRecord.FromJson(b),
            "manifeste" => b => UpdateManifest.FromJson(b),
            "invitation" => b => Invitation.FromJson(b),
            "reponse" => b => InvitationResponse.FromJson(b),
            "parc" => b => FleetRecord.FromJson(b),
            "services" => b => ServiceListRecord.FromJson(b),
            "avis" => b => RecoveryNotice.FromJson(b),
            _ => throw new ArgumentOutOfRangeException(nameof(reader)),
        };
        var samples = new List<byte[]>
        {
            Array.Empty<byte>(), "null"u8.ToArray(), "{}"u8.ToArray(), "[]"u8.ToArray(), "\"x\""u8.ToArray(), "{\"Format\":99}"u8.ToArray(),
            "{\"Sequence\":-1,\"Members\":null}"u8.ToArray(), Encoding.UTF8.GetBytes(new string('[', 10_000)),
        };
        if (reader == "journal") samples.Add(File.ReadAllBytes(Directory.GetFiles(FolderJournal.JournalDirectory(_dir), "*.json").Order().Last()));
        var rng = new Random(reader.Length * 7919);
        foreach (var seed in samples.ToList())
            for (int i = 0; i < 40 && seed.Length > 0; i++) samples.Add(Mutate(seed, rng));
        foreach (var sample in samples)
        {
            try { read(sample); }
            catch (Exception ex) when (IsDataError(ex)) { }
            catch (Exception ex) { Assert.Fail($"{reader} : erreur inattendue {ex.GetType().Name} : {ex.Message}"); }
        }
    }
}
