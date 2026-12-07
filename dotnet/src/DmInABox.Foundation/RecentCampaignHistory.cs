namespace DmInABox.Foundation;

/// <summary>A bounded piece of earlier player or DM conversation, treated as untrusted data.</summary>
public sealed record HistoryMessage(string Role, string Content);

/// <summary>Selects recent completed turns without including the current or future actions.</summary>
public static class RecentCampaignHistory
{
    /// <summary>Returns up to eight turns, 2,000 characters per message and 8,000 characters overall.</summary>
    public static IReadOnlyList<HistoryMessage> Select(IReadOnlyList<CampaignPost> posts, long beforeSequence)
    {
        var eligible = posts.Where(post => post.Sequence < beforeSequence && post.Status == "COMPLETED" &&
                post.Author == "PLAYER" && post.Content is not null && post.Response is not null)
            .OrderByDescending(post => post.Sequence).Take(8);
        var turns = new List<HistoryMessage[]>();
        var remaining = 8000;
        foreach (var post in eligible)
        {
            var player = Truncate(post.Content, 2000);
            var dm = Truncate(post.Response!, 2000);
            var size = player.Length + dm.Length;
            if (size > remaining)
                break;
            turns.Add([new HistoryMessage("player", player), new HistoryMessage("dm", dm)]);
            remaining -= size;
        }
        turns.Reverse();
        return turns.SelectMany(turn => turn).ToArray();
    }

    private static string Truncate(string value, int limit)
    {
        if (value.Length <= limit)
            return value;
        var end = limit;
        if (char.IsHighSurrogate(value[end - 1]) && char.IsLowSurrogate(value[end]))
            end--;
        return value[..end];
    }
}
