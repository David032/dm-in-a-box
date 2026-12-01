package org.dminabox.model;

import java.time.OffsetDateTime;
import java.util.List;
import java.util.UUID;

/**
 * A forum entry and its processing outcome.
 *
 * @param id forum post identifier
 * @param actionId associated durable action identifier
 * @param sequence campaign order
 * @param author player or DM
 * @param content original action text
 * @param response final or interim response text
 * @param status processing status
 * @param failureMessage safe failure reason, if any
 * @param tools journaled rule, dice, or state results
 * @param createdAt creation time
 */
public record CampaignPost(
        UUID id,
        UUID actionId,
        long sequence,
        String author,
        String content,
        String response,
        String status,
        String failureMessage,
        List<ToolOutcome> tools,
        OffsetDateTime createdAt) {
}
