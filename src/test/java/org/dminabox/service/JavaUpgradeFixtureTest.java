package org.dminabox.service;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import java.util.List;
import java.util.UUID;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable;
import org.springframework.ai.chat.messages.AssistantMessage;
import org.springframework.ai.chat.model.ChatModel;
import org.springframework.ai.chat.model.ChatResponse;
import org.springframework.ai.chat.model.Generation;
import org.springframework.ai.chat.prompt.Prompt;
import org.springframework.ai.ollama.api.OllamaChatOptions;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.context.SpringBootTest;
import org.springframework.boot.test.context.TestConfiguration;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Import;
import org.springframework.context.annotation.Primary;
import org.springframework.jdbc.core.JdbcTemplate;

@EnabledIfEnvironmentVariable(named = "JAVA_UPGRADE_FIXTURE", matches = "true")
@SpringBootTest(properties = "campaign.worker.enabled=false")
@Import(JavaUpgradeFixtureTest.MockModelConfiguration.class)
class JavaUpgradeFixtureTest {
    @Autowired private CampaignService campaigns;
    @Autowired private OllamaDungeonMaster dungeonMaster;
    @Autowired private ChatModel model;
    @Autowired private JdbcTemplate jdbc;

    @TestConfiguration(proxyBeanMethods = false)
    static class MockModelConfiguration {
        @Bean
        @Primary
        ChatModel controlledModel() {
            return mock(ChatModel.class);
        }
    }

    @Test
    void leavesAJavaWrittenActionInterruptedAfterJournalledTools() {
        when(model.getOptions()).thenReturn(OllamaChatOptions.builder().model("test").build());
        campaigns.createCampaign("Java campaign", "Ada", "Human", "Fighter", 10);
        UUID id = campaigns.submitPlayerAction("java-upgrade", "I attack.");
        var action = campaigns.claimNext().orElseThrow();
        var calls = AssistantMessage.builder().toolCalls(List.of(
                new AssistantMessage.ToolCall("roll", "function", "rollDice",
                        "{\"formula\":\"1d20+2\",\"reason\":\"attack\"}"),
                new AssistantMessage.ToolCall("rules", "function", "searchRules",
                        "{\"query\":\"attack\"}"))).build();
        when(model.call(any(Prompt.class)))
                .thenReturn(new ChatResponse(List.of(new Generation(calls))))
                .thenReturn(new ChatResponse(List.of(new Generation(new AssistantMessage("Resolve the attack.")))))
                .thenThrow(new IllegalStateException("Simulated interruption."));
        assertThrows(IllegalStateException.class, () -> dungeonMaster.resolve(action));
        assertEquals(2, jdbc.queryForObject(
                "SELECT count(*) FROM action_model_step WHERE action_id = ?", Integer.class, id));
        assertEquals(2, jdbc.queryForObject("""
                SELECT count(*) FROM action_journal
                WHERE action_id = ? AND tool_key IN ('tool:0:0', 'tool:0:1')
                """, Integer.class, id));
    }
}
