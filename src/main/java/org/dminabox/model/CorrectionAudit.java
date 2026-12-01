package org.dminabox.model;

import java.time.OffsetDateTime;

/**
 * An immutable record of a player-requested state correction.
 *
 * @param sequence campaign action order
 * @param fieldName corrected campaign field
 * @param oldValue value before correction
 * @param newValue value after correction
 * @param createdAt correction time
 */
public record CorrectionAudit(
        long sequence,
        String fieldName,
        String oldValue,
        String newValue,
        OffsetDateTime createdAt) {
}
