package org.dminabox.service;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.times;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.util.List;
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

@EnabledIfEnvironmentVariable(named = "JAVA_ROLLBACK_VERIFY", matches = "true")
@SpringBootTest(properties = "campaign.worker.enabled=false")
@Import(JavaRollbackVerificationTest.MockModelConfiguration.class)
class JavaRollbackVerificationTest {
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
    void restoredJavaBackupRecoversTheOriginalJournalWithoutRerolling() {
        when(model.getOptions()).thenReturn(OllamaChatOptions.builder().model("test").build());
        when(model.call(any(Prompt.class))).thenReturn(new ChatResponse(List.of(new Generation(
                new AssistantMessage("{\"response\":\"Recovered.\",\"effects\":[]}")))));
        campaigns.recoverInterruptedActions();
        var action = campaigns.claimNext().orElseThrow();
        String roll = jdbc.queryForObject("""
                SELECT result FROM action_journal WHERE action_id = ? AND tool_key = 'tool:0:0'
                """, String.class, action.id());
        var resolution = dungeonMaster.resolve(action);
        campaigns.completePlayerAction(action.id(), resolution);
        assertEquals(roll, jdbc.queryForObject("""
                SELECT result FROM action_journal WHERE action_id = ? AND tool_key = 'tool:0:0'
                """, String.class, action.id()));
        assertEquals("COMPLETED", jdbc.queryForObject(
                "SELECT status FROM campaign_action WHERE id = ?", String.class, action.id()));
        verify(model, times(1)).call(any(Prompt.class));
    }
}
