using Algosafe.Core.Diagnostics;
using Algosafe.Core.Keys;

namespace Algosafe.Tests;

/// <summary>Batterie d'essais de « Options pour les développeurs » : partie noyau et fichier de résultats.</summary>
public class SelfTestTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCoreBatteryPassesWithAndWithoutADomain(bool domain)
    {
        var work = TestData.TempDir();
        var share = TestData.TempDir();
        var store = new IdentityStore(Path.Combine(share, ".algosafe-annuaire"));
        IMemberKeyProtector protector;
        if (domain)
        {
            protector = new IdentityProtector(new MaskedSimulation("S-1-5-21-9-9-9-1001"), store, null);
            store.Create(protector);
        }
        else
        {
            var keep = new KeepInTest();
            var (record, local, _) = OffDomainIdentity.Create("Essai", keep, TestData.FastArgon);
            store.PublishOffDomain(record);
            protector = new IdentityProtector(null, store, OffDomainIdentity.Open(local, keep));
        }
        var run = new SelfTestRun();
        new CoreSelfTest(run, work, share, protector, store, new PinStore(Path.Combine(work, "epingles"))).Run();
        Assert.True(run.Failed == 0 && run.Skipped == 0 && run.Passed >= 18, run.Report("essai"));
        Delete(work);
        Delete(share);
    }

    /// <summary>L'avis « ! Fichiers chiffrés par Algosafe.txt » est en lecture seule : Windows refuse de l'effacer tel quel.</summary>
    private static void Delete(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void AFailureIsReportedAndDoesNotStopTheNextTests()
    {
        var run = new SelfTestRun();
        run.Fact("Windows", "11");
        run.Group("Groupe");
        Assert.False(run.Check("raté", () => throw new IOException("disque plein")));
        Assert.False(run.Check("impossible", () => throw new SelfTestSkippedException("pas de TPM")));
        Assert.True(run.Check("réussi", () => "12 Mo/s"));
        Assert.Equal((1, 1, 1), (run.Passed, run.Failed, run.Skipped));
        var text = run.Report("1.2.3");
        Assert.Contains("Résultat : 1 réussi(s), 1 échec(s), 1 non fait(s)", text);
        Assert.Contains("Groupe / raté : IOException : disque plein", text); // échecs rappelés en tête
        Assert.Contains("Windows : 11", text);
        Assert.Contains("NON FAIT impossible", text);
        Assert.Contains("12 Mo/s", text);
    }

    [Fact]
    public void StoppingInterruptsTheBattery()
    {
        using var stop = new CancellationTokenSource();
        var run = new SelfTestRun(stop.Token);
        run.Check("un", () => { stop.Cancel(); return null; });
        Assert.Throws<OperationCanceledException>(() => run.Check("deux", () => null));
        Assert.Single(run.Results);
    }

    /// <summary>La simulation laisse le secret lisible dans l'enveloppe, ce que la batterie refuse à juste titre : on le masque.</summary>
    private sealed class MaskedSimulation(string sid) : IMemberKeyProtector
    {
        private readonly InsecureSimulationProtector _inner = new(sid);
        private static byte[] Mask(ReadOnlySpan<byte> data) { var b = data.ToArray(); for (int i = 0; i < b.Length; i++) b[i] ^= 0x5A; return b; }
        public string CurrentUserSid => _inner.CurrentUserSid;
        public byte[] Protect(string to, ReadOnlySpan<byte> secret) => _inner.Protect(to, Mask(secret));
        public byte[]? TryUnprotect(byte[] blob) => _inner.TryUnprotect(blob) is { } b ? Mask(b) : null;
    }

    private sealed class KeepInTest : ILocalKeyProtection
    {
        public string Kind => "essai";
        public byte[] Protect(ReadOnlySpan<byte> secret) => secret.ToArray();
        public byte[] Unprotect(byte[] blob) => (byte[])blob.Clone();
    }
}
