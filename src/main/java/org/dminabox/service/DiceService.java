package org.dminabox.service;

import tools.jackson.core.JacksonException;
import tools.jackson.databind.ObjectMapper;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.dminabox.model.RollOutcome;
import org.springframework.stereotype.Service;

/**
 * Validates bounded dice expressions and journals each roll before returning it.
 */
@Service
public class DiceService {
    private static final Pattern FORMULA = Pattern.compile("^(\\d{1,2})d(\\d{1,4})([+-]\\d{1,4})?$", Pattern.CASE_INSENSITIVE);
    private static final int MAX_DICE = 20;
    private static final int MAX_SIDES = 1000;
    private static final int MAX_MODIFIER = 1000;

    private final ActionJournal journal;
    private final ObjectMapper objectMapper;
    private final SecureRandom random = new SecureRandom();

    /**
     * Creates the campaign dice tool.
     *
     * @param journal durable action journal
     * @param objectMapper JSON serializer for journal entries
     */
    public DiceService(ActionJournal journal, ObjectMapper objectMapper) {
        this.journal = journal;
        this.objectMapper = objectMapper;
    }

    /**
     * Rolls a supported expression or reuses the result saved by an earlier attempt.
     *
     * @param actionId owning campaign action
     * @param toolKey stable roll position within that action
     * @param formula dice expression, such as {@code 1d20+3}
     * @param reason short explanation shown in the tool journal
     * @return the original durable roll outcome
     */
    public RollOutcome roll(UUID actionId, String toolKey, String formula, String reason) {
        validate(formula);
        String normalized = formula.replace(" ", "").toLowerCase();
        return journal.findResult(actionId, toolKey)
                .map(this::readOutcome)
                .orElseGet(() -> persistNewRoll(actionId, toolKey, normalized, reason));
    }

    private RollOutcome persistNewRoll(UUID actionId, String toolKey, String formula, String reason) {
        Matcher matcher = FORMULA.matcher(formula);
        if (!matcher.matches()) {
            throw new IllegalArgumentException("Unsupported dice expression.");
        }
        int count = Integer.parseInt(matcher.group(1));
        int sides = Integer.parseInt(matcher.group(2));
        int modifier = matcher.group(3) == null ? 0 : Integer.parseInt(matcher.group(3));

        List<Integer> dice = new ArrayList<>(count);
        int total = modifier;
        for (int i = 0; i < count; i++) {
            int result = random.nextInt(sides) + 1;
            dice.add(result);
            total += result;
        }
        RollOutcome outcome = new RollOutcome(formula, reason, List.copyOf(dice), total);
        String json = writeOutcome(outcome);
        String request = objectMapper.writeValueAsString(Map.of("formula", formula, "reason", reason));
        String saved = journal.recordOnce(actionId, toolKey, "DICE_ROLL", request, json);
        return readOutcome(saved);
    }

    /**
     * Validates a dice expression without rolling it.
     * @param formula requested dice expression
     */
    public void validate(String formula) {
        if (formula == null) {
            throw new IllegalArgumentException("Missing dice expression.");
        }
        formula = formula.replace(" ", "").toLowerCase();
        Matcher matcher = FORMULA.matcher(formula);
        if (!matcher.matches()) {
            throw new IllegalArgumentException("Unsupported dice expression.");
        }
        int count = Integer.parseInt(matcher.group(1));
        int sides = Integer.parseInt(matcher.group(2));
        int modifier = matcher.group(3) == null ? 0 : Integer.parseInt(matcher.group(3));
        if (count < 1 || count > MAX_DICE || sides < 2 || sides > MAX_SIDES || Math.abs(modifier) > MAX_MODIFIER) {
            throw new IllegalArgumentException("Dice expression exceeds the supported limits.");
        }

    }

    private String writeOutcome(RollOutcome outcome) {
        try {
            return objectMapper.writeValueAsString(outcome);
        } catch (JacksonException e) {
            throw new IllegalStateException("Could not serialize the dice result.", e);
        }
    }

    private RollOutcome readOutcome(String json) {
        try {
            return objectMapper.readValue(json, RollOutcome.class);
        } catch (JacksonException e) {
            throw new IllegalStateException("Could not read the saved dice result.", e);
        }
    }
}
