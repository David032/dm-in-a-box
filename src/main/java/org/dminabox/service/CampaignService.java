package org.dminabox.service;

import com.fasterxml.jackson.core.JsonProcessingException;
import com.fasterxml.jackson.core.type.TypeReference;
import com.fasterxml.jackson.databind.ObjectMapper;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;
import java.util.regex.Pattern;
import org.dminabox.model.ActionRecord;
import org.dminabox.model.CampaignPost;
import org.dminabox.model.CampaignView;
import org.dminabox.model.CharacterSheet;
import org.dminabox.model.CorrectionAudit;
import org.dminabox.model.DmResolution;
import org.dminabox.model.DmResolution.GameEffect;
import org.springframework.dao.EmptyResultDataAccessException;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

/**
 * Owns campaign persistence, action ordering, retries, corrections, and atomic state commits.
 */
@Service
public class CampaignService {
    private static final Pattern FACT_KEY = Pattern.compile("[\\p{L}\\p{N}_. -]{1,60}");
    private static final int MAX_INVENTORY_ITEMS = 50;

    private final JdbcTemplate jdbc;
    private final ObjectMapper objectMapper;
    private final ActionJournal journal;

    /**
     * Creates the transaction-backed campaign service.
     *
     * @param jdbc JDBC access to PostgreSQL
     * @param objectMapper serializer for structured campaign state
     * @param journal durable tool-result journal
     */
    public CampaignService(JdbcTemplate jdbc, ObjectMapper objectMapper, ActionJournal journal) {
        this.jdbc = jdbc;
        this.objectMapper = objectMapper;
        this.journal = journal;
    }

    /**
     * Reports whether this installation has its single campaign.
     *
     * @return true after character setup has completed
     */
    @Transactional(readOnly = true)
    public boolean hasCampaign() {
        return jdbc.queryForObject("SELECT count(*) FROM campaign", Integer.class) > 0;
    }

    /**
     * Creates the one campaign and initial level-one character.
     *
     * @param campaignName short campaign title
     * @param characterName character name
     * @param species character species
     * @param className character class
     * @param hitPoints starting and maximum hit points
     */
    @Transactional
    public void createCampaign(String campaignName, String characterName, String species, String className, int hitPoints) {
        if (hasCampaign()) {
            throw new IllegalStateException("A campaign has already been created.");
        }
        UUID campaignId = UUID.randomUUID();
        UUID actionId = UUID.randomUUID();
        jdbc.update("""
                INSERT INTO campaign (id, campaign_slot, name) VALUES (?, 1, ?)
                """, campaignId, campaignName.trim());
        jdbc.update("""
                INSERT INTO character_sheet
                    (campaign_id, name, species, class_name, level, hit_points, max_hit_points, inventory)
                VALUES (?, ?, ?, ?, 1, ?, ?, ?)
                """, campaignId, characterName.trim(), species.trim(), className.trim(), hitPoints, hitPoints,
                writeJson(List.of("Traveler's clothes", "Rations")));
        jdbc.update("""
                INSERT INTO campaign_action
                    (id, campaign_id, sequence, idempotency_key, kind, input, status)
                VALUES (?, ?, 0, ?, 'PLAYER', 'Character setup', 'COMPLETED')
                """, actionId, campaignId, "setup:" + campaignId);
        jdbc.update("""
                INSERT INTO campaign_post
                    (id, action_id, campaign_id, sequence, author, content, response, status)
                VALUES (?, ?, ?, 0, 'PLAYER', 'Character setup', 'Your campaign is ready. Tell me what you do.', 'COMPLETED')
                """, UUID.randomUUID(), actionId, campaignId);
    }

    /**
     * Reads the current campaign, character sheet, forum, and correction audit.
     *
     * @return current campaign view
     */
    @Transactional(readOnly = true)
    public CampaignView getCampaignView() {
        CampaignRow campaign = jdbc.queryForObject("""
                SELECT id, name, facts, encounter_state
                FROM campaign WHERE campaign_slot = 1
                """, (rs, rowNum) -> new CampaignRow(
                rs.getObject("id", UUID.class),
                rs.getString("name"),
                rs.getString("facts"),
                rs.getString("encounter_state")));
        CharacterSheet character = readCharacter(campaign.id());
        List<CampaignPost> posts = jdbc.query("""
                SELECT p.id, p.action_id, p.sequence, p.author, p.content, p.response,
                       p.status, p.failure_message, p.created_at
                FROM campaign_post p WHERE p.campaign_id = ? ORDER BY p.sequence
                """, (rs, rowNum) -> new CampaignPost(
                rs.getObject("id", UUID.class),
                rs.getObject("action_id", UUID.class),
                rs.getLong("sequence"),
                rs.getString("author"),
                rs.getString("content"),
                rs.getString("response"),
                rs.getString("status"),
                rs.getString("failure_message"),
                List.of(),
                rs.getObject("created_at", OffsetDateTime.class)), campaign.id());
        posts = posts.stream()
                .map(post -> new CampaignPost(
                        post.id(), post.actionId(), post.sequence(), post.author(), post.content(),
                        post.response(), post.status(), post.failureMessage(),
                        journal.entries(post.actionId()), post.createdAt()))
                .toList();
        List<CorrectionAudit> corrections = jdbc.query("""
                SELECT a.sequence, c.field_name, c.old_value, c.new_value, c.created_at
                FROM character_correction c
                JOIN campaign_action a ON a.id = c.action_id
                WHERE c.campaign_id = ? ORDER BY a.sequence DESC
                """, (rs, rowNum) -> new CorrectionAudit(
                rs.getLong("sequence"),
                rs.getString("field_name"),
                rs.getString("old_value"),
                rs.getString("new_value"),
                rs.getObject("created_at", OffsetDateTime.class)), campaign.id());
        return new CampaignView(
                campaign.id(),
                campaign.name(),
                character,
                campaign.encounterState(),
                readFacts(campaign.facts()),
                posts,
                corrections);
    }

    /**
     * Adds one player post idempotently and gives it the next durable campaign sequence.
     *
     * @param idempotencyKey client-generated retry key
     * @param content player action
     * @return id of the original or newly accepted action
     */
    @Transactional
    public UUID submitPlayerAction(String idempotencyKey, String content) {
        UUID campaignId = lockCampaign();
        return enqueue(campaignId, idempotencyKey, "PLAYER", content.trim(), null);
    }

    /**
     * Enqueues a player-requested correction as an ordered, auditable action.
     *
     * @param idempotencyKey client-generated retry key
     * @param field field to correct
     * @param value requested field value
     * @param reason correction explanation
     * @return id of the original or newly accepted action
     */
    @Transactional
    public UUID submitCorrection(String idempotencyKey, String field, String value, String reason) {
        if (!List.of("hitPoints", "inventory", "encounterState").contains(nullToEmpty(field))) {
            throw new IllegalArgumentException("That campaign field cannot be corrected here.");
        }
        UUID campaignId = lockCampaign();
        CharacterSheet character = readCharacter(campaignId);
        switch (field) {
            case "hitPoints" -> {
                int hitPoints = Integer.parseInt(value);
                if (hitPoints < 0 || hitPoints > character.maxHitPoints()) {
                    throw new IllegalArgumentException("Hit points must be between zero and the character's maximum.");
                }
            }
            case "inventory" -> parseInventory(value);
            case "encounterState" -> requireEncounterState(value);
            default -> throw new IllegalArgumentException("That campaign field cannot be corrected here.");
        }
        Map<String, String> payload = Map.of("field", field, "value", value.trim());
        return enqueue(campaignId, idempotencyKey, "CORRECTION",
                "Correction request for " + field + " (" + value.trim() + "): " + reason.trim(), writeJson(payload));
    }

    /**
     * Claims the earliest runnable action while preventing a later turn from passing it.
     *
     * @return a claimed action, or empty when the campaign is idle or blocked
     */
    @Transactional
    public Optional<ActionRecord> claimNext() {
        List<ActionRecord> candidates = jdbc.query("""
                SELECT a.id, a.campaign_id, a.sequence, a.kind, a.input, a.payload
                FROM campaign_action a
                WHERE a.status = 'PENDING'
                  AND NOT EXISTS (
                    SELECT 1 FROM campaign_action earlier
                    WHERE earlier.campaign_id = a.campaign_id
                      AND earlier.sequence < a.sequence
                      AND earlier.status <> 'COMPLETED'
                  )
                ORDER BY a.sequence
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """, (rs, rowNum) -> new ActionRecord(
                rs.getObject("id", UUID.class),
                rs.getObject("campaign_id", UUID.class),
                rs.getLong("sequence"),
                rs.getString("kind"),
                rs.getString("input"),
                rs.getString("payload")));
        if (candidates.isEmpty()) {
            return Optional.empty();
        }
        ActionRecord action = candidates.getFirst();
        jdbc.update("""
                UPDATE campaign_action SET status = 'PROCESSING', attempts = attempts + 1, updated_at = now()
                WHERE id = ?
                """, action.id());
        jdbc.update("""
                UPDATE campaign_post SET status = 'PROCESSING', updated_at = now()
                WHERE action_id = ?
                """, action.id());
        return Optional.of(action);
    }

    /**
     * Completes a player action while committing its response and all allowed game changes together.
     *
     * @param actionId action being completed
     * @param resolution DM narrative and validated effect proposals
     */
    @Transactional
    public void completePlayerAction(UUID actionId, DmResolution resolution) {
        ActionRow action = getProcessingAction(actionId);
        jdbc.queryForObject("SELECT id FROM campaign WHERE id = ? FOR UPDATE",
                (rs, rowNum) -> rs.getObject(1, UUID.class), action.campaignId());
        CharacterSheet character = readCharacter(action.campaignId());
        CampaignRow campaign = getCampaignRow(action.campaignId());
        CharacterSheet updatedCharacter = applyEffects(character, resolution.effects());
        Map<String, String> facts = new LinkedHashMap<>(readFacts(campaign.facts()));
        String encounterState = campaign.encounterState();
        for (GameEffect effect : safeEffects(resolution.effects())) {
            if ("fact".equals(effect.type())) {
                if (!FACT_KEY.matcher(nullToEmpty(effect.key())).matches() || effect.value() == null
                        || effect.value().length() > 400 || (!facts.containsKey(effect.key()) && facts.size() >= 50)) {
                    throw new IllegalArgumentException("DM proposed an invalid campaign fact.");
                }
                facts.put(effect.key(), effect.value());
            } else if ("encounter".equals(effect.type())) {
                encounterState = requireEncounterState(effect.value());
            }
        }
        jdbc.update("""
                UPDATE character_sheet
                SET hit_points = ?, inventory = ?, updated_at = now()
                WHERE campaign_id = ?
                """, updatedCharacter.hitPoints(), writeJson(updatedCharacter.inventory()), action.campaignId());
        jdbc.update("""
                UPDATE campaign SET facts = ?, encounter_state = ? WHERE id = ?
                """, writeJson(facts), encounterState, action.campaignId());
        journal.recordOnce(actionId, "campaign-update", "CAMPAIGN_UPDATE",
                writeJson(safeEffects(resolution.effects())),
                writeJson(Map.of("hitPoints", updatedCharacter.hitPoints(),
                        "inventory", updatedCharacter.inventory(),
                        "facts", facts,
                        "encounterState", encounterState)));
        completePost(actionId, resolution.response());
    }

    /**
     * Applies and audits a correction, completing the action in the same transaction.
     *
     * @param actionId correction action
     */
    @Transactional
    public void completeCorrection(UUID actionId) {
        ActionRow action = getProcessingAction(actionId);
        Map<String, String> payload = readMap(action.payload());
        String field = payload.get("field");
        String value = payload.get("value");
        jdbc.queryForObject("SELECT id FROM campaign WHERE id = ? FOR UPDATE",
                (rs, rowNum) -> rs.getObject(1, UUID.class), action.campaignId());
        CharacterSheet character = readCharacter(action.campaignId());
        CampaignRow campaign = getCampaignRow(action.campaignId());
        String oldValue;
        String newValue;
        String response;
        switch (field) {
            case "hitPoints" -> {
                int hitPoints = Integer.parseInt(value);
                if (hitPoints < 0 || hitPoints > character.maxHitPoints()) {
                    throw new IllegalArgumentException("Hit points must be between zero and the character's maximum.");
                }
                oldValue = Integer.toString(character.hitPoints());
                newValue = Integer.toString(hitPoints);
                jdbc.update("UPDATE character_sheet SET hit_points = ?, updated_at = now() WHERE campaign_id = ?",
                        hitPoints, action.campaignId());
                response = "Character hit points corrected from " + oldValue + " to " + newValue + ".";
            }
            case "inventory" -> {
                List<String> inventory = parseInventory(value);
                oldValue = writeJson(character.inventory());
                newValue = writeJson(inventory);
                jdbc.update("UPDATE character_sheet SET inventory = ?, updated_at = now() WHERE campaign_id = ?",
                        newValue, action.campaignId());
                response = "Character inventory corrected.";
            }
            case "encounterState" -> {
                oldValue = campaign.encounterState();
                newValue = requireEncounterState(value);
                jdbc.update("UPDATE campaign SET encounter_state = ? WHERE id = ?", newValue, action.campaignId());
                response = "Encounter state corrected to " + newValue + ".";
            }
            default -> throw new IllegalArgumentException("That campaign field cannot be corrected here.");
        }
        jdbc.update("""
                INSERT INTO character_correction (id, action_id, campaign_id, field_name, old_value, new_value)
                VALUES (?, ?, ?, ?, ?, ?)
                """, UUID.randomUUID(), actionId, action.campaignId(), field, oldValue, newValue);
        journal.recordOnce(actionId, "campaign-update", "PLAYER_CORRECTION",
                writeJson(payload), writeJson(Map.of("field", field, "oldValue", oldValue, "newValue", newValue)));
        completePost(actionId, response);
    }

    /**
     * Marks a failed action visibly and leaves it blocking later sequence numbers.
     *
     * @param actionId failed action
     * @param publicMessage safe explanation displayed in the forum
     */
    @Transactional
    public void failAction(UUID actionId, String publicMessage) {
        jdbc.update("""
                UPDATE campaign_action SET status = 'FAILED', failure_message = ?, updated_at = now()
                WHERE id = ? AND status = 'PROCESSING'
                """, publicMessage, actionId);
        jdbc.update("""
                UPDATE campaign_post SET status = 'FAILED', failure_message = ?, response = ?, updated_at = now()
                WHERE action_id = ?
                """, publicMessage, publicMessage, actionId);
    }

    /**
     * Requeues a failed action without deleting its durable tool results.
     *
     * @param actionId action selected for retry
     */
    @Transactional
    public void retryAction(UUID actionId) {
        ActionRow action = findAction(actionId)
                .orElseThrow(() -> new IllegalArgumentException("Campaign action does not exist."));
        jdbc.queryForObject("SELECT id FROM campaign WHERE id = ? FOR UPDATE",
                (rs, rowNum) -> rs.getObject(1, UUID.class), action.campaignId());
        int updated = jdbc.update("""
                UPDATE campaign_action SET status = 'PENDING', updated_at = now()
                WHERE id = ? AND status = 'FAILED'
                """, actionId);
        if (updated == 1) {
            jdbc.update("""
                    UPDATE campaign_post SET status = 'PENDING', response = 'Retry queued; previous failure is retained.',
                        updated_at = now()
                    WHERE action_id = ?
                    """, actionId);
        }
    }

    /**
     * Requeues actions left in the transient processing state by a stopped single application instance.
     */
    @Transactional
    public void recoverInterruptedActions() {
        jdbc.update("""
                UPDATE campaign_action SET status = 'PENDING', updated_at = now()
                WHERE status = 'PROCESSING'
                """);
        jdbc.update("""
                UPDATE campaign_post SET status = 'PENDING', updated_at = now(),
                    response = 'Recovered after an interrupted processing attempt.'
                WHERE status = 'PROCESSING'
                """);
    }

    private UUID enqueue(UUID campaignId, String idempotencyKey, String kind, String input, String payload) {
        Optional<UUID> existing = jdbc.query("""
                SELECT id FROM campaign_action WHERE campaign_id = ? AND idempotency_key = ?
                """, rs -> rs.next() ? Optional.of(rs.getObject(1, UUID.class)) : Optional.empty(),
                campaignId, idempotencyKey);
        if (existing.isPresent()) {
            return existing.get();
        }
        long sequence = jdbc.queryForObject(
                "SELECT coalesce(max(sequence), 0) + 1 FROM campaign_action WHERE campaign_id = ?",
                Long.class, campaignId);
        UUID actionId = UUID.randomUUID();
        jdbc.update("""
                INSERT INTO campaign_action
                    (id, campaign_id, sequence, idempotency_key, kind, input, payload, status)
                VALUES (?, ?, ?, ?, ?, ?, ?, 'PENDING')
                """, actionId, campaignId, sequence, idempotencyKey, kind, input, payload);
        jdbc.update("""
                INSERT INTO campaign_post (id, action_id, campaign_id, sequence, author, content, status)
                VALUES (?, ?, ?, ?, 'PLAYER', ?, 'PENDING')
                """, UUID.randomUUID(), actionId, campaignId, sequence, input);
        return actionId;
    }

    private UUID lockCampaign() {
        return jdbc.queryForObject("""
                SELECT id FROM campaign WHERE campaign_slot = 1 FOR UPDATE
                """, (rs, rowNum) -> rs.getObject(1, UUID.class));
    }

    private CharacterSheet readCharacter(UUID campaignId) {
        return jdbc.queryForObject("""
                SELECT name, species, class_name, level, hit_points, max_hit_points, inventory
                FROM character_sheet WHERE campaign_id = ?
                """, (rs, rowNum) -> new CharacterSheet(
                rs.getString("name"),
                rs.getString("species"),
                rs.getString("class_name"),
                rs.getInt("level"),
                rs.getInt("hit_points"),
                rs.getInt("max_hit_points"),
                readList(rs.getString("inventory"))), campaignId);
    }

    private CampaignRow getCampaignRow(UUID campaignId) {
        return jdbc.queryForObject("""
                SELECT id, name, facts, encounter_state FROM campaign WHERE id = ?
                """, (rs, rowNum) -> new CampaignRow(
                rs.getObject("id", UUID.class),
                rs.getString("name"),
                rs.getString("facts"),
                rs.getString("encounter_state")), campaignId);
    }

    private ActionRow getProcessingAction(UUID actionId) {
        return jdbc.queryForObject("""
                SELECT id, campaign_id, sequence, kind, input, payload
                FROM campaign_action WHERE id = ? AND status = 'PROCESSING' FOR UPDATE
                """, (rs, rowNum) -> new ActionRow(
                rs.getObject("id", UUID.class),
                rs.getObject("campaign_id", UUID.class),
                rs.getLong("sequence"),
                rs.getString("kind"),
                rs.getString("input"),
                rs.getString("payload")), actionId);
    }

    private Optional<ActionRow> findAction(UUID actionId) {
        try {
            return Optional.of(jdbc.queryForObject("""
                    SELECT id, campaign_id, sequence, kind, input, payload
                    FROM campaign_action WHERE id = ?
                    """, (rs, rowNum) -> new ActionRow(
                    rs.getObject("id", UUID.class),
                    rs.getObject("campaign_id", UUID.class),
                    rs.getLong("sequence"),
                    rs.getString("kind"),
                    rs.getString("input"),
                    rs.getString("payload")), actionId));
        } catch (EmptyResultDataAccessException e) {
            return Optional.empty();
        }
    }

    private void completePost(UUID actionId, String response) {
        if (response == null || response.isBlank() || response.length() > 10000) {
            throw new IllegalArgumentException("DM response must contain between 1 and 10000 characters.");
        }
        jdbc.update("""
                UPDATE campaign_action SET status = 'COMPLETED', updated_at = now()
                WHERE id = ? AND status = 'PROCESSING'
                """, actionId);
        int posts = jdbc.update("""
                UPDATE campaign_post SET status = 'COMPLETED', response = ?, updated_at = now()
                WHERE action_id = ? AND status = 'PROCESSING'
                """, response, actionId);
        if (posts != 1) {
            throw new IllegalStateException("The action post could not be completed.");
        }
    }

    private CharacterSheet applyEffects(CharacterSheet character, List<GameEffect> effects) {
        int hp = character.hitPoints();
        List<String> inventory = new ArrayList<>(character.inventory());
        for (GameEffect effect : safeEffects(effects)) {
            if ("damage".equals(effect.type()) || "heal".equals(effect.type())) {
                if (effect.amount() < 1 || effect.amount() > 100) {
                    throw new IllegalArgumentException("DM proposed an invalid hit-point change.");
                }
                hp = "damage".equals(effect.type())
                        ? Math.max(0, hp - effect.amount())
                        : Math.min(character.maxHitPoints(), hp + effect.amount());
            } else if ("inventory_add".equals(effect.type())) {
                String item = requireInventoryItem(effect.value());
                if (inventory.size() >= MAX_INVENTORY_ITEMS) {
                    throw new IllegalArgumentException("Character inventory is full.");
                }
                inventory.add(item);
            } else if ("inventory_remove".equals(effect.type())) {
                String item = requireInventoryItem(effect.value());
                boolean removed = inventory.removeIf(existing -> existing.equalsIgnoreCase(item));
                if (!removed) {
                    throw new IllegalArgumentException("DM tried to remove an item not in the character inventory.");
                }
            } else if (!List.of("fact", "encounter").contains(nullToEmpty(effect.type()))) {
                throw new IllegalArgumentException("DM proposed an unsupported campaign effect.");
            }
        }
        return new CharacterSheet(character.name(), character.species(), character.className(), character.level(),
                hp, character.maxHitPoints(), List.copyOf(inventory));
    }

    private List<GameEffect> safeEffects(List<GameEffect> effects) {
        if (effects == null) {
            return List.of();
        }
        if (effects.size() > 10 || effects.stream().anyMatch(effect -> effect == null || effect.type() == null)) {
            throw new IllegalArgumentException("DM proposed too many or malformed campaign effects.");
        }
        return effects;
    }

    private List<String> parseInventory(String value) {
        if (value == null || value.isBlank()) {
            return List.of();
        }
        List<String> items = java.util.Arrays.stream(value.split(","))
                .map(String::trim)
                .filter(item -> !item.isEmpty())
                .map(this::requireInventoryItem)
                .toList();
        if (items.size() > MAX_INVENTORY_ITEMS) {
            throw new IllegalArgumentException("Inventory can contain at most 50 items.");
        }
        return items;
    }

    private String requireInventoryItem(String value) {
        if (value == null || value.isBlank() || value.length() > 100 || value.matches(".*[\\r\\n].*")) {
            throw new IllegalArgumentException("Inventory item must be between 1 and 100 characters.");
        }
        return value.trim();
    }

    private String requireEncounterState(String state) {
        if (state == null || !List.of("NOT_STARTED", "IN_PROGRESS", "COMPLETED").contains(state)) {
            throw new IllegalArgumentException("Encounter state must be NOT_STARTED, IN_PROGRESS, or COMPLETED.");
        }
        return state;
    }

    private List<String> readList(String json) {
        try {
            return objectMapper.readValue(json, new TypeReference<>() {
            });
        } catch (JsonProcessingException e) {
            throw new IllegalStateException("Could not read the character inventory.", e);
        }
    }

    private Map<String, String> readFacts(String json) {
        try {
            return objectMapper.readValue(json, new TypeReference<>() {
            });
        } catch (JsonProcessingException e) {
            throw new IllegalStateException("Could not read campaign facts.", e);
        }
    }

    private Map<String, String> readMap(String json) {
        try {
            return objectMapper.readValue(json, new TypeReference<>() {
            });
        } catch (JsonProcessingException e) {
            throw new IllegalStateException("Could not read the correction action.", e);
        }
    }

    private String writeJson(Object value) {
        try {
            return objectMapper.writeValueAsString(value);
        } catch (JsonProcessingException e) {
            throw new IllegalStateException("Could not serialize campaign state.", e);
        }
    }

    private String nullToEmpty(String value) {
        return value == null ? "" : value;
    }

    private record CampaignRow(UUID id, String name, String facts, String encounterState) {
    }

    private record ActionRow(UUID id, UUID campaignId, long sequence, String kind, String input, String payload) {
    }
}
