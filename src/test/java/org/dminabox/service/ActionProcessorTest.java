package org.dminabox.service;

import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.junit.jupiter.api.Assertions.assertFalse;

import org.junit.jupiter.api.Test;

class ActionProcessorTest {
    @Test
    void reportsMissingModelActionably() {
        RuntimeException failure = new RuntimeException("call failed",
                new RuntimeException("HTTP 404 - {\"error\":\"model 'gemma4:e2b' not found\"}"));
        assertTrue(ActionProcessor.failureMessage(failure).contains("ollama pull"));
    }

    @Test
    void keepsGenericMessageForOtherFailures() {
        assertFalse(ActionProcessor.failureMessage(new RuntimeException("boom")).contains("ollama pull"));
    }
}
