package org.dminabox.model;

import java.util.List;

/**
 * A dice result persisted before it is sent to the language model.
 *
 * @param formula requested dice expression
 * @param reason reason for the roll
 * @param dice individual die results
 * @param total total after modifier
 */
public record RollOutcome(String formula, String reason, List<Integer> dice, int total) {
}
