package org.dminabox.service;

import org.dminabox.model.ActionRecord;
import org.dminabox.model.DmResolution;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.boot.context.event.ApplicationReadyEvent;
import org.springframework.context.event.EventListener;
import org.springframework.boot.autoconfigure.condition.ConditionalOnProperty;
import org.springframework.scheduling.annotation.Scheduled;
import org.springframework.stereotype.Component;

/**
 * Processes one eligible campaign action at a time and makes failures recoverable.
 */
@Component
@ConditionalOnProperty(name = "campaign.worker.enabled", havingValue = "true", matchIfMissing = true)
public class ActionProcessor {
    private static final Logger LOGGER = LoggerFactory.getLogger(ActionProcessor.class);

    private final CampaignService campaigns;
    private final OllamaDungeonMaster dungeonMaster;

    /**
     * Creates the single-campaign action worker.
     *
     * @param campaigns transaction-backed action queue
     * @param dungeonMaster local model and game-tool coordinator
     */
    public ActionProcessor(CampaignService campaigns, OllamaDungeonMaster dungeonMaster) {
        this.campaigns = campaigns;
        this.dungeonMaster = dungeonMaster;
    }

    /**
     * Recovers transient processing states left by a previous stopped application instance.
     */
    @EventListener(ApplicationReadyEvent.class)
    public void recoverAfterRestart() {
        campaigns.recoverInterruptedActions();
    }

    /**
     * Claims and processes at most one action in sequence.
     */
    @Scheduled(fixedDelayString = "${campaign.worker.poll-delay:1500}")
    public void processNext() {
        campaigns.claimNext().ifPresent(this::process);
    }

    private void process(ActionRecord action) {
        try {
            if ("CORRECTION".equals(action.kind())) {
                campaigns.completeCorrection(action.id());
            } else {
                DmResolution resolution = dungeonMaster.resolve(action);
                campaigns.completePlayerAction(action.id(), resolution);
            }
        } catch (RuntimeException exception) {
            LOGGER.error("Campaign action {} failed during processing ({}).",
                    action.id(), exception.getClass().getSimpleName());
            try {
                campaigns.failAction(action.id(), failureMessage(exception));
            } catch (RuntimeException persistenceFailure) {
                LOGGER.error("Could not persist failure state for action {} ({}).",
                        action.id(), persistenceFailure.getClass().getSimpleName());
            }
        }
    }

    static String failureMessage(Throwable failure) {
        for (Throwable cause = failure; cause != null; cause = cause.getCause()) {
            String message = cause.getMessage();
            if (message != null && message.toLowerCase(java.util.Locale.ROOT).contains("model")
                    && (message.contains("not found") || message.contains("404"))) {
                return "The configured language model is not available in Ollama. Pull it (docker compose up ollama-pull, or ollama pull <OLLAMA_MODEL>), then retry.";
            }
        }
        return "The DM could not complete this action. Check the local application logs, then retry.";
    }}
