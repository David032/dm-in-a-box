package org.dminabox.model;

/**
 * A searchable SRD passage with a stable local source reference.
 *
 * @param source bundled Markdown filename
 * @param heading source section heading
 * @param excerpt bounded matching passage
 * @param score local lexical relevance score
 */
public record RuleHit(String source, String heading, String excerpt, int score) {
}
