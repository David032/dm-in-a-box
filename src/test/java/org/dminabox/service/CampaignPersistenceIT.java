package org.dminabox.service;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.Mockito.reset;
import static org.mockito.Mockito.when;
import java.util.List;
import java.util.UUID;
import org.dminabox.model.ActionRecord;
import org.dminabox.model.DmResolution;
import org.dminabox.model.DmResolution.GameEffect;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.boot.webmvc.test.autoconfigure.AutoConfigureMockMvc;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.context.SpringBootTest;
import org.springframework.boot.test.context.TestConfiguration;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Import;
import org.springframework.context.annotation.Primary;
import org.springframework.ai.chat.messages.AssistantMessage;
import org.springframework.ai.chat.model.ChatModel;
import org.springframework.ai.chat.model.ChatResponse;
import org.springframework.ai.chat.model.Generation;
import org.springframework.ai.chat.prompt.Prompt;
import org.springframework.ai.ollama.api.OllamaChatOptions;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.test.web.servlet.MockMvc;
import org.springframework.test.context.DynamicPropertyRegistry;
import org.springframework.test.context.DynamicPropertySource;
import org.testcontainers.postgresql.PostgreSQLContainer;
import org.testcontainers.junit.jupiter.Container;
import org.testcontainers.junit.jupiter.Testcontainers;
import static org.springframework.security.test.web.servlet.request.SecurityMockMvcRequestPostProcessors.csrf;
import static org.springframework.security.test.web.servlet.request.SecurityMockMvcRequestPostProcessors.user;
import static org.springframework.test.web.servlet.request.MockMvcRequestBuilders.get;
import static org.springframework.test.web.servlet.request.MockMvcRequestBuilders.post;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.redirectedUrl;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.status;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.view;
import static org.mockito.Mockito.mock;

@Testcontainers
@AutoConfigureMockMvc
@SpringBootTest(properties = "campaign.worker.enabled=false")
@Import(CampaignPersistenceIT.MockModelConfiguration.class)
class CampaignPersistenceIT {
    @Container
    private static final PostgreSQLContainer DATABASE =
            new PostgreSQLContainer("postgres:17-alpine");

    @Autowired
    private CampaignService campaigns;

    @Autowired
    private ActionJournal journal;

    @Autowired
    private JdbcTemplate jdbc;

    @Autowired
    private MockMvc mockMvc;

    @Autowired
    private ChatModel model;

    @Autowired
    private OllamaDungeonMaster dungeonMaster;

    @TestConfiguration(proxyBeanMethods = false)
    static class MockModelConfiguration {
        @Bean
        @Primary
        ChatModel controlledModel() {
            return mock(ChatModel.class);
        }
    }

    @DynamicPropertySource
    static void databaseProperties(DynamicPropertyRegistry registry) {
        registry.add("spring.datasource.url", DATABASE::getJdbcUrl);
        registry.add("spring.datasource.username", DATABASE::getUsername);
        registry.add("spring.datasource.password", DATABASE::getPassword);
        registry.add("campaign.auth.username", () -> "integration-player");
        registry.add("campaign.auth.password", () -> "integration-password-is-long");
    }

    @BeforeEach
    void resetDatabase() {
        jdbc.execute("TRUNCATE TABLE campaign CASCADE");
        reset(model);
        when(model.getOptions()).thenReturn(OllamaChatOptions.builder().model("test").build());
    }

    @Test
    void modelFailureAndRestartReplayToolCallsAndCommitEffectsOnce() {
        campaigns.createCampaign("Test campaign", "Ada", "Human", "Fighter", 10);
        UUID action = campaigns.submitPlayerAction("tool-recovery", "I attack.");
        ActionRecord claimed = campaigns.claimNext().orElseThrow();
        var toolCalls = AssistantMessage.builder().toolCalls(List.of(
                new AssistantMessage.ToolCall("a", "function", "rollDice",
                        "{\"formula\":\"1d20+2\",\"reason\":\"attack\"}"),
                new AssistantMessage.ToolCall("b", "function", "searchRules",
                        "{\"query\":\"attack\"}"))).build();
        when(model.call(any(Prompt.class)))
                .thenReturn(new ChatResponse(List.of(new Generation(toolCalls))))
                .thenReturn(new ChatResponse(List.of(new Generation(new AssistantMessage("Resolve the attack.")))))
                .thenThrow(new IllegalStateException("model unavailable"))
                .thenReturn(new ChatResponse(List.of(new Generation(new AssistantMessage(
                        "{\"response\":\"Done.\",\"effects\":[{\"type\":\"damage\",\"amount\":2}]}")))));

        assertThrows(IllegalStateException.class, () -> dungeonMaster.resolve(claimed));
        String roll = journal.findResult(action, "tool:0:0").orElseThrow();
        campaigns.recoverInterruptedActions();
        ActionRecord recovered = campaigns.claimNext().orElseThrow();
        campaigns.completePlayerAction(action, dungeonMaster.resolve(recovered));

        assertEquals(roll, journal.findResult(action, "tool:0:0").orElseThrow());
        assertEquals(8, campaigns.getCampaignView().character().hitPoints());
        assertEquals(1, journal.entries(action).stream().filter(entry -> entry.toolType().equals("DICE_ROLL")).count());
        assertEquals(1, jdbc.queryForObject("SELECT count(*) FROM action_model_step WHERE action_id = ? AND step = 0",
                Integer.class, action));
    }

    @Test
    void duplicateSubmissionAndRestartReuseTheSameRollAndCommitOneStateChange() {
        campaigns.createCampaign("Test campaign", "Ada", "Human", "Fighter", 10);
        UUID action = campaigns.submitPlayerAction("same-request", "I attack the goblin.");
        UUID duplicate = campaigns.submitPlayerAction("same-request", "A different duplicate payload.");
        assertEquals(action, duplicate);

        ActionRecord claimed = campaigns.claimNext().orElseThrow();
        assertEquals(action, claimed.id());
        String originalRoll = journal.recordOnce(action, "roll:0", "DICE_ROLL",
                "1d20+3", "{\"total\":17}");

        campaigns.recoverInterruptedActions();
        ActionRecord recovered = campaigns.claimNext().orElseThrow();
        assertEquals(action, recovered.id());
        assertEquals(originalRoll, journal.recordOnce(action, "roll:0", "DICE_ROLL",
                "1d20+3", "{\"total\":2}"));
        campaigns.completePlayerAction(action,
                new DmResolution("The goblin falls.", List.of(new GameEffect("damage", 3, null, null, null))));

        assertEquals(7, campaigns.getCampaignView().character().hitPoints());
        assertEquals(1, jdbc.queryForObject(
                "SELECT count(*) FROM campaign_action WHERE id = ? AND status = 'COMPLETED'",
                Integer.class, action));
        assertEquals(1, journal.entries(action).stream()
                .filter(entry -> entry.toolType().equals("DICE_ROLL")).count());
    }

    @Test
    void failedActionBlocksLaterWorkUntilTheOriginalIsRetried() {
        campaigns.createCampaign("Test campaign", "Ada", "Human", "Fighter", 10);
        UUID firstId = campaigns.submitPlayerAction("first", "I open the door.");
        UUID secondId = campaigns.submitPlayerAction("second", "I enter the room.");

        ActionRecord first = campaigns.claimNext().orElseThrow();
        String originalRoll = journal.recordOnce(firstId, "roll:0", "DICE_ROLL",
                "1d20+2", "{\"total\":18}");
        campaigns.failAction(first.id(), "The local DM is unavailable.");
        assertTrue(campaigns.claimNext().isEmpty());

        campaigns.retryAction(firstId);
        assertEquals(firstId, campaigns.claimNext().orElseThrow().id());
        assertEquals(originalRoll, journal.recordOnce(firstId, "roll:0", "DICE_ROLL",
                "1d20+2", "{\"total\":3}"));
        campaigns.completePlayerAction(firstId,
                new DmResolution("The door opens.", List.of(new GameEffect("damage", 2, null, null, null))));
        assertEquals(secondId, campaigns.claimNext().orElseThrow().id());
        assertEquals(8, campaigns.getCampaignView().character().hitPoints());
        assertEquals(1, journal.entries(firstId).stream()
                .filter(entry -> entry.toolType().equals("DICE_ROLL")).count());
        assertFalse(campaigns.getCampaignView().posts().stream()
                .filter(post -> post.actionId().equals(secondId))
                .findFirst().orElseThrow().status().equals("COMPLETED"));
    }

    @Test
    void recentHistoryIsReconstructedFromCompletedPostsAfterRetryAndRecovery() {
        campaigns.createCampaign("Test campaign", "Ada", "Human", "Fighter", 10);
        UUID completed = campaigns.submitPlayerAction("history-first", "I open the door.");
        campaigns.claimNext().orElseThrow();
        campaigns.completePlayerAction(completed, new DmResolution("The door opens.", List.of()));
        UUID current = campaigns.submitPlayerAction("history-current", "I enter the room.");
        ActionRecord claimed = campaigns.claimNext().orElseThrow();
        campaigns.failAction(current, "Temporary failure.");
        campaigns.retryAction(current);
        campaigns.claimNext().orElseThrow();
        campaigns.recoverInterruptedActions();
        ActionRecord recovered = campaigns.claimNext().orElseThrow();

        var history = RecentCampaignHistory.select(campaigns.getCampaignView().posts(), recovered.sequence());
        assertEquals(claimed.sequence(), recovered.sequence());
        assertEquals(new RecentCampaignHistory.HistoryMessage("player", "I open the door."),
                history.get(history.size() - 2));
        assertEquals(new RecentCampaignHistory.HistoryMessage("dm", "The door opens."),
                history.get(history.size() - 1));
        assertFalse(history.stream().anyMatch(message -> message.content().equals("I enter the room.")));
    }

    @Test
    void forumRequiresAuthenticationAndCsrfAndAcceptsIdempotentPosts() throws Exception {
        mockMvc.perform(get("/status")).andExpect(status().is3xxRedirection());

        campaigns.createCampaign("Test campaign", "Ada", "Human", "Fighter", 10);
        mockMvc.perform(get("/").with(user("integration-player")))
                .andExpect(status().isOk())
                .andExpect(view().name("campaign"));

        mockMvc.perform(post("/actions")
                        .with(user("integration-player"))
                        .with(csrf())
                        .param("idempotencyKey", "browser-request-1")
                        .param("content", "I inspect the room."))
                .andExpect(status().is3xxRedirection())
                .andExpect(redirectedUrl("/"));
        mockMvc.perform(post("/actions")
                        .with(user("integration-player"))
                        .param("idempotencyKey", "browser-request-1")
                        .param("content", "I submit the same form again."))
                .andExpect(status().isForbidden());

        assertEquals(1, jdbc.queryForObject(
                "SELECT count(*) FROM campaign_action WHERE idempotency_key = 'browser-request-1'",
                Integer.class));
    }

    @Test
    void rejectsUnlistedModelEffectsWithoutCommittingTheResponseOrState() {
        campaigns.createCampaign("Test campaign", "Ada", "Human", "Fighter", 10);
        UUID actionId = campaigns.submitPlayerAction("invalid-effect", "I do something.");
        campaigns.claimNext().orElseThrow();

        assertThrows(IllegalArgumentException.class, () -> campaigns.completePlayerAction(
                actionId,
                new DmResolution("This must not be committed.", List.of(
                        new GameEffect("run_arbitrary_tool", 0, null, null, null)))));

        assertEquals(10, campaigns.getCampaignView().character().hitPoints());
        assertEquals(0, journal.entries(actionId).size());
        assertEquals("PROCESSING", campaigns.getCampaignView().posts().stream()
                .filter(post -> post.actionId().equals(actionId))
                .findFirst().orElseThrow().status());
    }
}
