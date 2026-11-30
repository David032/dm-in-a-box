package org.dminabox.service;

import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;
import java.io.IOException;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

class RuleSearchServiceTest {
    private RuleSearchService rules;

    @BeforeEach
    void setUp() throws IOException {
        rules = new RuleSearchService();
    }

    @Test
    void findsRelevantRulesWithStableSourceReferences() {
        var results = rules.search("opportunity attack when leaving reach", 5);

        assertFalse(results.isEmpty());
        assertTrue(results.stream().anyMatch(hit -> hit.source().equals("playing-the-game.md")
                && hit.heading().contains("Opportunity Attacks")));
        assertTrue(results.stream().anyMatch(hit -> hit.excerpt().contains("Opportunity Attack")));
    }

    @Test
    void returnsNoResultsForAQueryMissingFromThePinnedCorpus() {
        assertTrue(rules.search("qzxvjbar-sdfkjzqxvbb", 5).isEmpty());
    }
}
