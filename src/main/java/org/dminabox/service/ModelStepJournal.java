package org.dminabox.service;

import java.util.Optional;
import java.util.UUID;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

/**
 * Stores private model decisions separately from the player-visible tool journal.
 */
@Service
public class ModelStepJournal {
    private final JdbcTemplate jdbc;

    /**
     * Creates the model-step repository.
     * @param jdbc database access
     */
    public ModelStepJournal(JdbcTemplate jdbc) {
        this.jdbc = jdbc;
    }

    /**
     * Reads a saved model decision for replay after a failure.
     * @param actionId owning action
     * @param step zero-based model round
     * @return the serialized decision, if present
     */
    @Transactional(readOnly = true)
    public Optional<String> find(UUID actionId, int step) {
        return jdbc.query("SELECT response FROM action_model_step WHERE action_id = ? AND step = ?",
                rs -> rs.next() ? Optional.of(rs.getString(1)) : Optional.empty(), actionId, step);
    }

    /**
     * Saves a model decision before any corresponding tool is executed.
     * @param actionId owning action
     * @param step zero-based model round
     * @param response serialized decision
     * @return the saved decision
     */
    @Transactional
    public String recordOnce(UUID actionId, int step, String response) {
        jdbc.update("""
                INSERT INTO action_model_step (action_id, step, response) VALUES (?, ?, ?)
                ON CONFLICT (action_id, step) DO NOTHING
                """, actionId, step, response);
        return find(actionId, step).orElseThrow(() -> new IllegalStateException("Model step was not persisted."));
    }
}
