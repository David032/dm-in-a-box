package org.dminabox.service;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertSame;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import ch.qos.logback.classic.Logger;
import ch.qos.logback.classic.spi.ILoggingEvent;
import ch.qos.logback.core.read.ListAppender;
import org.junit.jupiter.api.Test;
import org.slf4j.LoggerFactory;
import org.springframework.ai.chat.client.ChatClientRequest;
import org.springframework.ai.chat.client.ChatClientResponse;
import org.springframework.ai.chat.client.advisor.api.CallAdvisorChain;

class ModelMetadataAdvisorTest {
    @Test
    void logsOnlyMetadataAndPropagatesFailure() {
        Logger logger = (Logger) LoggerFactory.getLogger(ModelMetadataAdvisor.class);
        ListAppender<ILoggingEvent> events = new ListAppender<>();
        events.start();
        logger.addAppender(events);
        try {
            var request = mock(ChatClientRequest.class);
            var chain = mock(CallAdvisorChain.class);
            var response = mock(ChatClientResponse.class);
            var advisor = new ModelMetadataAdvisor(true);
            when(chain.nextCall(request)).thenReturn(response)
                    .thenThrow(new IllegalStateException("secret player prompt"));

            assertSame(response, advisor.adviseCall(request, chain));
            assertThrows(IllegalStateException.class, () -> advisor.adviseCall(request, chain));
            assertEquals(2, events.list.size());
            assertTrue(events.list.stream().noneMatch(event ->
                    event.getFormattedMessage().contains("secret player prompt")
                            || event.getThrowableProxy() != null));
        } finally {
            logger.detachAppender(events);
            events.stop();
        }
    }

    @Test
    void disabledAdvisorDoesNotLog() {
        Logger logger = (Logger) LoggerFactory.getLogger(ModelMetadataAdvisor.class);
        ListAppender<ILoggingEvent> events = new ListAppender<>();
        events.start();
        logger.addAppender(events);
        try {
            var request = mock(ChatClientRequest.class);
            var chain = mock(CallAdvisorChain.class);
            var response = mock(ChatClientResponse.class);
            when(chain.nextCall(request)).thenReturn(response);
            assertSame(response, new ModelMetadataAdvisor(false).adviseCall(request, chain));
            assertTrue(events.list.isEmpty());
        } finally {
            logger.detachAppender(events);
            events.stop();
        }
    }
}
