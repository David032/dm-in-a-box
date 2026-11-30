package org.dminabox.model;

import java.util.List;

/**
 * A DM response and proposed, server-validated campaign effects.
 *
 * @param response player-facing narrative
 * @param effects constrained game-state changes to validate and commit
 */
public record DmResolution(String response, List<GameEffect> effects) {
    /**
     * A constrained, typed game-state operation returned by the DM.
     *
     * @param type allowed effect type
     * @param amount hit-point delta amount, when relevant
     * @param operation inventory operation, when relevant
     * @param key campaign fact key, when relevant
     * @param value inventory item, fact value, or encounter state
     */
    public record GameEffect(String type, int amount, String operation, String key, String value) {
    }
}
