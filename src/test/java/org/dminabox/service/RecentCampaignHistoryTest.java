package org.dminabox.service;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;

import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;
import org.dminabox.model.CampaignPost;
import org.junit.jupiter.api.Test;

class RecentCampaignHistoryTest {
    @Test
    void selectsOnlyCompletedEarlierTurnsInOrderWithSeparateRoles() {
        List<CampaignPost> posts = List.of(
                post(4, "COMPLETED", "later", "later response"),
                post(2, "FAILED", "failed", "failed response"),
                post(3, "COMPLETED", "second", "second response"),
                post(1, "COMPLETED", "first", "first response"));

        assertEquals(List.of(
                new RecentCampaignHistory.HistoryMessage("player", "first"),
                new RecentCampaignHistory.HistoryMessage("dm", "first response"),
                new RecentCampaignHistory.HistoryMessage("player", "second"),
                new RecentCampaignHistory.HistoryMessage("dm", "second response")),
                RecentCampaignHistory.select(posts, 4));
    }

    @Test
    void boundsConversationAndNeverSplitsSurrogatePairs() {
        List<CampaignPost> posts = new ArrayList<>();
        for (int i = 0; i < 10; i++) {
            posts.add(post(i, "COMPLETED", "a".repeat(1999) + "\uD83D\uDE00", "b".repeat(3000)));
        }
        var selected = RecentCampaignHistory.select(posts, 10);
        assertEquals(4, selected.size());
        assertEquals(1999, selected.get(0).content().length());
        assertFalse(Character.isHighSurrogate(selected.get(0).content().charAt(1998)));
        assertEquals(2000, selected.get(1).content().length());
    }

    @Test
    void retainsOnlyTheEightNewestTurns() {
        List<CampaignPost> posts = new ArrayList<>();
        for (int i = 0; i < 10; i++) {
            posts.add(post(i, "COMPLETED", "player " + i, "dm " + i));
        }

        var selected = RecentCampaignHistory.select(posts, 10);
        assertEquals(16, selected.size());
        assertEquals("player 2", selected.get(0).content());
        assertEquals("dm 9", selected.get(15).content());
    }

    private static CampaignPost post(long sequence, String status, String content, String response) {
        return new CampaignPost(UUID.randomUUID(), UUID.randomUUID(), sequence, "PLAYER",
                content, response, status, null, List.of(), OffsetDateTime.now());
    }
}
