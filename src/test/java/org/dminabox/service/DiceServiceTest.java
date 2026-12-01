package org.dminabox.service;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import tools.jackson.databind.json.JsonMapper;
import java.util.HashMap;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;
import org.dminabox.model.RollOutcome;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.mockito.Mockito;

class DiceServiceTest {
    private ActionJournal journal;
    private DiceService dice;
    private final Map<String, String> saved = new HashMap<>();
    private final UUID actionId = UUID.randomUUID();

    @BeforeEach
    void setUp() {
        journal = Mockito.mock(ActionJournal.class);
        dice = new DiceService(journal, new JsonMapper());
        Mockito.when(journal.findResult(any(UUID.class), anyString()))
                .thenAnswer(invocation -> Optional.ofNullable(saved.get(invocation.getArgument(1))));
        Mockito.when(journal.recordOnce(any(UUID.class), anyString(), anyString(), anyString(), anyString()))
                .thenAnswer(invocation -> saved.computeIfAbsent(
                        invocation.getArgument(1), key -> invocation.getArgument(4)));
    }

    @Test
    void reusesTheOriginalRollForTheSameActionToolKey() {
        RollOutcome first = dice.roll(actionId, "roll:0", "1d20+3", "attack");
        RollOutcome recovered = dice.roll(actionId, "roll:0", "1d20+3", "attack retry");

        assertEquals(first, recovered);
        assertTrue(first.total() >= 4 && first.total() <= 23);
        verify(journal).recordOnce(Mockito.eq(actionId), Mockito.eq("roll:0"), Mockito.eq("DICE_ROLL"),
                Mockito.argThat(request -> request.contains("\"formula\":\"1d20+3\"")
                        && request.contains("\"reason\":\"attack\"")), Mockito.eq(saved.get("roll:0")));
    }

    @Test
    void rejectsUnsupportedOrUnboundedRollsBeforeJournaling() {
        assertThrows(IllegalArgumentException.class, () -> dice.roll(actionId, "bad:0", "21d20", "oversized"));
        assertThrows(IllegalArgumentException.class, () -> dice.roll(actionId, "bad:1", "1d1", "invalid die"));
        assertThrows(IllegalArgumentException.class, () -> dice.roll(actionId, "bad:2", "1d20; rm -rf", "invalid"));

        verify(journal, never()).recordOnce(any(UUID.class), anyString(), anyString(), anyString(), anyString());
    }
}
