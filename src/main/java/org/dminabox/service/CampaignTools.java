package org.dminabox.service;

import java.util.UUID;
import org.springframework.ai.tool.annotation.Tool;
import org.springframework.ai.tool.annotation.ToolParam;
import tools.jackson.databind.ObjectMapper;

/**
 * The only capabilities exposed to the DM model for a single action.
 */
public class CampaignTools {
    private final UUID actionId;
    private final ActionJournal journal;
    private final DiceService dice;
    private final RuleSearchService rules;
    private final ObjectMapper mapper;
    private String key;

    CampaignTools(UUID actionId, ActionJournal journal, DiceService dice,
            RuleSearchService rules, ObjectMapper mapper) {
        this.actionId = actionId;
        this.journal = journal;
        this.dice = dice;
        this.rules = rules;
        this.mapper = mapper;
    }

    void key(String key) {
        this.key = key;
    }

    /**
     * Rolls a bounded expression and returns its durable outcome.
     * @param formula dice expression
     * @param reason short explanation of the roll
     * @return serialized outcome
     */
    @Tool(description = "Roll bounded dice for this action; use the returned result, never invent a roll.")
    public String rollDice(@ToolParam(description = "Dice expression, for example 1d20+2") String formula,
            @ToolParam(description = "Brief reason for this roll") String reason) {
        if (key == null || reason == null || reason.isBlank() || reason.length() > 160) {
            throw new IllegalArgumentException("Invalid dice request.");
        }
        return mapper.writeValueAsString(dice.roll(actionId, key, formula, reason));
    }

    /**
     * Searches the local rules corpus and saves the result for replay.
     * @param query short rules question
     * @return serialized rule excerpts
     */
    @Tool(description = "Search the local rules corpus for relevant passages.")
    public String searchRules(@ToolParam(description = "Short rules question") String query) {
        if (key == null || query == null || query.isBlank() || query.length() > 500) {
            throw new IllegalArgumentException("Invalid rules query.");
        }
        return journal.findResult(actionId, key).orElseGet(() ->
                journal.recordOnce(actionId, key, "SRD_SEARCH", query,
                        mapper.writeValueAsString(rules.search(query, 5))));
    }
}
