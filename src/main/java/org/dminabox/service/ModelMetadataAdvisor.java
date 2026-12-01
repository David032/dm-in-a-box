package org.dminabox.service;

import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.ai.chat.client.ChatClientRequest;
import org.springframework.ai.chat.client.ChatClientResponse;
import org.springframework.ai.chat.client.advisor.api.CallAdvisor;
import org.springframework.ai.chat.client.advisor.api.CallAdvisorChain;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.core.Ordered;
import org.springframework.stereotype.Component;

/**
 * Logs timing and failure type without logging model inputs, outputs, or tool payloads.
 */
@Component
public class ModelMetadataAdvisor implements CallAdvisor {
    private static final Logger LOGGER = LoggerFactory.getLogger(ModelMetadataAdvisor.class);
    private final boolean enabled;

    /**
     * Creates the metadata-only advisor.
     *
     * @param enabled whether interaction metadata logging is enabled
     */
    public ModelMetadataAdvisor(@Value("${campaign.ai.logging.enabled:false}") boolean enabled) {
        this.enabled = enabled;
    }

    @Override
    public ChatClientResponse adviseCall(ChatClientRequest request, CallAdvisorChain chain) {
        if (!enabled) {
            return chain.nextCall(request);
        }
        long start = System.nanoTime();
        try {
            ChatClientResponse response = chain.nextCall(request);
            LOGGER.info("DM model request completed in {} ms.", elapsedMillis(start));
            return response;
        } catch (RuntimeException exception) {
            LOGGER.warn("DM model request failed after {} ms ({}).",
                    elapsedMillis(start), exception.getClass().getSimpleName());
            throw exception;
        }
    }

    private long elapsedMillis(long start) {
        return (System.nanoTime() - start) / 1_000_000;
    }

    @Override
    public String getName() {
        return "dm-model-metadata";
    }

    @Override
    public int getOrder() {
        return Ordered.HIGHEST_PRECEDENCE + 400;
    }
}
