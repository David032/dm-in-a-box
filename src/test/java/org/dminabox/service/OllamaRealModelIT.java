package org.dminabox.service;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.UUID;
import org.dminabox.model.ActionRecord;
import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.context.SpringBootTest;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.test.context.DynamicPropertyRegistry;
import org.springframework.test.context.DynamicPropertySource;
import org.testcontainers.junit.jupiter.Container;
import org.testcontainers.junit.jupiter.Testcontainers;
import org.testcontainers.postgresql.PostgreSQLContainer;
import tools.jackson.databind.ObjectMapper;

/**
 * CI-only end-to-end check of the configured local model and real campaign tools.
 */
@Testcontainers
@SpringBootTest(properties = "campaign.worker.enabled=false")
class OllamaRealModelIT {
    @Container
    private static final PostgreSQLContainer DATABASE = new PostgreSQLContainer("postgres:17-alpine");

    @Autowired private CampaignService campaigns;
    @Autowired private OllamaDungeonMaster dungeonMaster;
    @Autowired private ActionJournal journal;
    @Autowired private JdbcTemplate jdbc;
    @Autowired private ObjectMapper mapper;

    @DynamicPropertySource
    static void properties(DynamicPropertyRegistry registry) {
        registry.add("spring.datasource.url", DATABASE::getJdbcUrl);
        registry.add("spring.datasource.username", DATABASE::getUsername);
        registry.add("spring.datasource.password", DATABASE::getPassword);
        registry.add("campaign.auth.password", () -> "integration-password-is-long");
        registry.add("spring.http.clients.read-timeout", () -> "10m");
    }

    @Test
    void realModelCallsDiceAndRulesAndCompletesATurn() {
        jdbc.execute("TRUNCATE TABLE campaign CASCADE");
        campaigns.createCampaign("Tool playtest", "Ada", "Human", "Fighter", 10);
        UUID id = campaigns.submitPlayerAction("real-model-playtest",
                "I attack a goblin. Please look up the attack rules and roll 1d20+2 for my attack.");
        ActionRecord action = campaigns.claimNext().orElseThrow();
        var resolution = dungeonMaster.resolve(action);
        assertFalse(resolution.response().isBlank());
        var entries = journal.entries(id);
        var roll = entries.stream().filter(entry -> entry.toolType().equals("DICE_ROLL")
                && entry.toolKey().startsWith("tool:")).findFirst().orElseThrow(
                        () -> new AssertionError("Model did not call the dice tool"));
        assertTrue(mapper.readTree(roll.request()).has("formula"));
        assertTrue(mapper.readTree(roll.result()).has("total"));
        var lookup = entries.stream().filter(entry -> entry.toolType().equals("SRD_SEARCH")
                && entry.toolKey().startsWith("tool:")).findFirst().orElseThrow(
                        () -> new AssertionError("Model did not call the rules tool"));
        assertFalse(lookup.request().isBlank());
        assertTrue(mapper.readTree(lookup.result()).isArray());
        campaigns.completePlayerAction(id, resolution);
        assertEquals("COMPLETED", campaigns.getCampaignView().posts().stream()
                .filter(post -> post.actionId().equals(id)).findFirst().orElseThrow().status());
    }
}
