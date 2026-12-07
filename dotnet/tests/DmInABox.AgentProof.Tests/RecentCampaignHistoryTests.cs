using DmInABox.Foundation;

namespace DmInABox.AgentProof.Tests;

public class RecentCampaignHistoryTests
{
    [Fact]
    public void SelectsNewestCompleteTurnsChronologicallyWithinAllLimits()
    {
        var posts = Enumerable.Range(1, 10).Select(i => Post(i, new string('x', 2200), new string('y', 2200))).ToList();
        posts.Add(Post(11, "pending", "not complete") with { Status = "PENDING" });
        posts.Add(Post(12, "current", "not history"));
        var history = RecentCampaignHistory.Select(posts, 12);
        Assert.Equal(4, history.Count);
        Assert.Equal(8000, history.Sum(message => message.Content.Length));
        Assert.All(history, message => Assert.True(message.Content.Length <= 2000));
        Assert.Equal(["player", "dm", "player", "dm"], history.Select(message => message.Role));
    }

    [Fact]
    public void DoesNotSplitSurrogatePairs()
    {
        var value = new string('a', 1999) + "😀" + "suffix";
        var history = RecentCampaignHistory.Select([Post(1, value, "result")], 2);
        Assert.Equal(1999, history[0].Content.Length);
    }

    private static CampaignPost Post(long sequence, string content, string response) =>
        new(Guid.NewGuid(), Guid.NewGuid(), sequence, "PLAYER", content, response, "COMPLETED", null, [], DateTimeOffset.UtcNow);
}
