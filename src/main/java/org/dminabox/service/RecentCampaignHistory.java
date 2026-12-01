package org.dminabox.service;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import org.dminabox.model.CampaignPost;

/**
 * Selects a bounded chronological conversation from durable completed forum posts.
 * The selected text is data, not a source of instructions.
 */
final class RecentCampaignHistory {
    private static final int MAX_TURNS = 8;
    private static final int MAX_CHARACTERS = 8000;
    private static final int MAX_MESSAGE_CHARACTERS = 2000;

    private RecentCampaignHistory() {
    }

    /**
     * Selects the newest completed player turns before the current action.
     *
     * @param posts campaign-scoped durable forum posts
     * @param beforeSequence exclusive current action sequence
     * @return player and DM messages in chronological order
     */
    static List<HistoryMessage> select(List<CampaignPost> posts, long beforeSequence) {
        List<CampaignPost> eligible = posts.stream()
                .filter(post -> post.sequence() < beforeSequence
                        && "COMPLETED".equals(post.status())
                        && "PLAYER".equals(post.author())
                        && post.content() != null
                        && post.response() != null)
                .sorted(Comparator.comparingLong(CampaignPost::sequence).reversed())
                .limit(MAX_TURNS)
                .toList();
        List<List<HistoryMessage>> turns = new ArrayList<>();
        int remaining = MAX_CHARACTERS;
        for (CampaignPost post : eligible) {
            String player = truncate(post.content(), MAX_MESSAGE_CHARACTERS);
            String dm = truncate(post.response(), MAX_MESSAGE_CHARACTERS);
            int size = player.length() + dm.length();
            if (size > remaining) {
                break;
            }
            turns.add(List.of(new HistoryMessage("player", player), new HistoryMessage("dm", dm)));
            remaining -= size;
        }
        List<HistoryMessage> history = new ArrayList<>();
        for (int i = turns.size() - 1; i >= 0; i--) {
            history.addAll(turns.get(i));
        }
        return List.copyOf(history);
    }

    private static String truncate(String text, int limit) {
        if (text.length() <= limit) {
            return text;
        }
        int end = limit;
        if (Character.isHighSurrogate(text.charAt(end - 1)) && Character.isLowSurrogate(text.charAt(end))) {
            end--;
        }
        return text.substring(0, end);
    }

    record HistoryMessage(String role, String content) {
    }
}
