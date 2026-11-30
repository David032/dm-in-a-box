package org.dminabox.model;

import java.util.UUID;

/**
 * The durable input and ordering information for one accepted campaign action.
 *
 * @param id action identifier
 * @param campaignId owning campaign identifier
 * @param sequence campaign order
 * @param kind player action or correction
 * @param input accepted player text
 * @param payload optional structured correction data
 */
public record ActionRecord(
        UUID id,
        UUID campaignId,
        long sequence,
        String kind,
        String input,
        String payload) {
}
