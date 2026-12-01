package org.dminabox.service;

import java.time.OffsetDateTime;
import java.util.List;
import java.util.Optional;
import java.util.UUID;
import org.dminabox.model.ToolOutcome;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

/**
 * Persists idempotent tool results so recovery reuses outcomes already observed by the DM.
 */
@Service
public class ActionJournal {
    private final JdbcTemplate jdbc;

    /**
     * Creates the journal repository.
     *
     * @param jdbc JDBC access to PostgreSQL
     */
    public ActionJournal(JdbcTemplate jdbc) {
        this.jdbc = jdbc;
    }

    /**
     * Gets a previously saved tool result without changing it.
     *
     * @param actionId owning action
     * @param toolKey stable key within the action
     * @return the saved result, if present
     */
    @Transactional(readOnly = true)
    public Optional<String> findResult(UUID actionId, String toolKey) {
        return jdbc.query(
                "SELECT result FROM action_journal WHERE action_id = ? AND tool_key = ?",
                resultSet -> resultSet.next() ? Optional.of(resultSet.getString(1)) : Optional.empty(),
                actionId,
                toolKey);
    }

    /**
     * Saves a tool result once and returns the winning value if another attempt already saved it.
     *
     * @param actionId owning action
     * @param toolKey stable key within the action
     * @param toolType tool name for audit display
     * @param request serialized request
     * @param result serialized outcome
     * @return the durable outcome
     */
    @Transactional
    public String recordOnce(UUID actionId, String toolKey, String toolType, String request, String result) {
        jdbc.update("""
                INSERT INTO action_journal (action_id, tool_key, tool_type, request, result)
                VALUES (?, ?, ?, ?, ?)
                ON CONFLICT (action_id, tool_key) DO NOTHING
                """, actionId, toolKey, toolType, request, result);
        return findResult(actionId, toolKey).orElseThrow(
                () -> new IllegalStateException("Tool journal result was not persisted."));
    }

    /**
     * Lists the durable tool history for an action in insertion order.
     *
     * @param actionId owning action
     * @return immutable-in-practice rows for the caller to render
     */
    @Transactional(readOnly = true)
    public List<ToolOutcome> entries(UUID actionId) {
        return jdbc.query("""
                SELECT tool_key, tool_type, request, result, created_at
                FROM action_journal WHERE action_id = ? ORDER BY created_at, tool_key
                """, (resultSet, rowNum) -> new ToolOutcome(
                resultSet.getString("tool_key"),
                resultSet.getString("tool_type"),
                resultSet.getString("request"),
                resultSet.getString("result"),
                resultSet.getObject("created_at", OffsetDateTime.class)), actionId);
    }
}
