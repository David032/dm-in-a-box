package org.dminabox.model;

import java.util.List;

/**
 * The persistent character state visible to the player and campaign DM.
 *
 * @param name character name
 * @param species character species
 * @param className character class
 * @param level current character level
 * @param hitPoints current hit points
 * @param maxHitPoints maximum hit points
 * @param inventory carried inventory entries
 */
public record CharacterSheet(
        String name,
        String species,
        String className,
        int level,
        int hitPoints,
        int maxHitPoints,
        List<String> inventory) {
}
