package org.dminabox.model;

import java.time.OffsetDateTime;

/**
 * An auditable search, roll, or state-update result attached to a forum action.
 *
 * @param toolKey stable key within the action
 * @param toolType bounded server-side tool name
 * @param request serialized tool request
 * @param result serialized durable result
 * @param createdAt journal timestamp
 */
public record ToolOutcome(
        String toolKey,
        String toolType,
        String request,
        String result,
        OffsetDateTime createdAt) {
}
