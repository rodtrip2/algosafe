using Algosafe.Core.Notifications;
using Microsoft.Extensions.Time.Testing;

namespace Algosafe.Tests;

/// <summary>Notifications de l'agent : une seule bulle au démarrage, regroupement ensuite, liste gardée.</summary>
public class NoticeCenterTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public void StartupNoticesGiveOneBubble()
    {
        var c = new NoticeCenter(_clock);
        for (int i = 0; i < 6; i++)
        {
            c.Add("Fichier en clair sur le partage", $"dossier {i}", warning: true);
            _clock.Advance(TimeSpan.FromSeconds(4));
            Assert.Null(c.TakeBubble());
        }
        c.Add("Sauvegarde", "Branchez votre disque", warning: false);
        _clock.Advance(TimeSpan.FromSeconds(6));
        var bubble = c.TakeBubble();
        Assert.NotNull(bubble);
        Assert.Null(bubble.Single);
        Assert.True(bubble.Warning);
        Assert.Contains("7", bubble.Title);
        Assert.Contains("Fichier en clair sur le partage (6)", bubble.Text);
        Assert.Null(c.TakeBubble());
        Assert.Equal(7, c.All.Count);
        Assert.Equal("Sauvegarde", c.All[0].Title); // la plus récente d'abord
    }

    [Fact]
    public void StartupBubbleDoesNotWaitForever()
    {
        var c = new NoticeCenter(_clock);
        for (int i = 0; i < 20; i++) { c.Add("t", i.ToString(), true); _clock.Advance(TimeSpan.FromSeconds(3)); }
        Assert.NotNull(c.TakeBubble()); // 60 s, malgré des notifications toutes les 3 s
    }

    [Fact]
    public void LaterASingleNoticeKeepsItsOwnBubbleAndCloseOnesAreGrouped()
    {
        var c = new NoticeCenter(_clock);
        _clock.Advance(TimeSpan.FromMinutes(5));
        bool opened = false;
        var n = c.Add("Conflit", "a.docx", true, () => opened = true);
        Assert.Null(c.TakeBubble());
        _clock.Advance(TimeSpan.FromSeconds(2));
        var bubble = c.TakeBubble();
        Assert.Same(n, bubble?.Single);
        bubble!.Single!.Open!();
        Assert.True(opened);

        c.Add("Conflit", "b.docx", true);
        _clock.Advance(TimeSpan.FromSeconds(1));
        c.Add("Conflit", "c.docx", true);
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Contains("2", c.TakeBubble()!.Title);
    }

    [Fact]
    public void ListHandlesRepeatsReadingAndRemoval()
    {
        var c = new NoticeCenter(_clock);
        c.Add("t", "a", true);
        c.MarkAllRead();
        Assert.Equal(0, c.Unread);
        Assert.False(c.Pending); // liste vue : plus de bulle
        c.Add("t", "a", true); // revient : non lue, sans doublon
        Assert.Single(c.All);
        Assert.Equal(1, c.Unread);
        var b = c.Add("t", "b", false, shown: true);
        c.Remove(c.All[1]);
        Assert.Same(b, Assert.Single(c.All));
        Assert.False(c.Pending); // la seule en attente a été retirée, l'autre a déjà eu sa bulle
        c.Clear();
        Assert.Empty(c.All);
        for (int i = 0; i < NoticeCenter.Limit + 5; i++) c.Add("t", i.ToString(), false);
        Assert.Equal(NoticeCenter.Limit, c.All.Count);
    }
}
