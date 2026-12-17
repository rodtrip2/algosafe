using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public class VersionRetentionTests
{
    private static string Name(DateTime at) => at.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void AutosaveDoesNotEraseThisMorningsVersion()
    {
        var now = new DateTime(2026, 12, 16, 18, 0, 0, DateTimeKind.Utc);
        // Enregistrement automatique toutes les 10 minutes depuis 8 h : 60 versions dans la journée.
        var names = Enumerable.Range(0, 60).Select(i => Name(now.AddHours(-10).AddMinutes(10 * i))).ToList();
        var pruned = SecureFolder.VersionsToPrune(names, now);
        Assert.Equal(10, pruned.Count); // 50 gardées sur les dernières 24 h
        Assert.DoesNotContain(names.Last(), pruned);
        Assert.Contains(names.First(), pruned); // les plus anciennes au-delà de 50 partent
    }

    [Fact]
    public void OlderVersionsThinOutByDayThenWeek()
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var names = new List<string>();
        for (int day = 1; day <= 300; day++)
            for (int h = 0; h < 3; h++) names.Add(Name(now.AddDays(-day).AddHours(-h)));
        var kept = names.Except(SecureFolder.VersionsToPrune(names, now)).ToList();
        // Une par jour sur 30 jours (les 10 dernières incluses), une par semaine jusqu'à 6 mois, rien au-delà.
        Assert.Equal(59, kept.Count); // 30 jours + 6 de plus parmi les 10 dernières + 23 semaines
        Assert.DoesNotContain(kept, n => now - DateTime.ParseExact(n, "yyyyMMddHHmmssfff", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal) > SecureFolder.VersionWeeklyUntil + TimeSpan.FromDays(1));
    }

    [Fact]
    public void TheLastTenAreAlwaysKept()
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var names = Enumerable.Range(0, 12).Select(i => Name(now.AddYears(-2).AddMinutes(i))).Append("nom-inattendu").ToList();
        var pruned = SecureFolder.VersionsToPrune(names, now);
        Assert.Equal(2, pruned.Count);
        Assert.DoesNotContain("nom-inattendu", pruned);
    }
}
