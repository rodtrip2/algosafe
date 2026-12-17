using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;

namespace Algosafe.Tests;

public class CodeChecksTests
{
    private static string Wrong(string code)
    {
        var wrong = new string(code.Select(c => c == '1' ? '2' : c == '2' ? '1' : c).ToArray());
        return wrong == code ? code.Replace('0', '9') : wrong;
    }

    [Fact]
    public void RecoveryCodeIsCheckedWithoutOpeningAnything()
    {
        var (_, priv, code) = RecoveryKeys.Generate("Responsable", TestData.FastArgon, hybrid: false);
        CodeChecks.TestRecoveryKey(priv, code);
        Assert.Throws<UnauthorizedAccessException>(() => CodeChecks.TestRecoveryKey(priv, Wrong(code)));
        Assert.Throws<ArgumentException>(() => CodeChecks.TestRecoveryKey(priv, " "));
        Assert.StartsWith("recuperation:", CodeChecks.IdOf(priv));
    }

    [Fact]
    public void IdentityPaperCodeIsCheckedWithoutChangingThisPc()
    {
        var (record, _, code) = OffDomainIdentity.Create("Alice", new FakeLocalProtection(), TestData.FastArgon, TestData.Hybrid);
        OffDomainIdentity.CheckPaperCode(record, code);
        Assert.Throws<UnauthorizedAccessException>(() => OffDomainIdentity.CheckPaperCode(record, Wrong(code)));
    }

    [Fact]
    public void RemindersComeAfterAMonthThenWeeklyUntilTestedThenYearly()
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var checks = new CodeChecks();
        string[] ids = ["recuperation:A", "personnel:B"];
        Assert.False(checks.RemindNow(ids, t0)); // première utilisation
        Assert.False(checks.RemindNow(ids, t0.AddDays(10)));
        Assert.True(checks.RemindNow(ids, t0.AddDays(31)));
        Assert.False(checks.RemindNow(ids, t0.AddDays(33))); // au plus une fois par semaine
        Assert.True(checks.RemindNow(ids, t0.AddDays(39)));

        checks.Succeeded("recuperation:A", t0.AddDays(40));
        checks.Succeeded("personnel:B", t0.AddDays(40));
        Assert.False(checks.RemindNow(ids, t0.AddDays(100)));
        Assert.Empty(checks.Due(ids, t0.AddDays(400)));
        Assert.True(checks.RemindNow(ids, t0.AddDays(406))); // un an après l'essai
        Assert.False(checks.RemindNow([], t0.AddDays(500))); // aucun code connu : aucun rappel

        var path = Path.Combine(TestData.TempDir(), "essais-codes.json");
        checks.Save(path);
        var loaded = CodeChecks.Load(path);
        Assert.Equal(2, loaded.Tested.Count);
        File.WriteAllText(path, "{ abîmé");
        Assert.Empty(CodeChecks.Load(path).Tested);
    }
}
