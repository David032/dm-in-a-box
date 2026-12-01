package org.dminabox.model;

import java.util.List;
import java.util.Map;
import java.util.UUID;

/**
 * Read-only campaign state assembled for the authenticated forum page.
 *
 * @param id campaign identifier
 * @param name campaign name
 * @param character current character sheet
 * @param encounterState current encounter state
 * @param facts recorded campaign facts
 * @param posts chronological forum entries
 * @param corrections auditable player corrections
 */
public record CampaignView(
        UUID id,
        String name,
        CharacterSheet character,
        String encounterState,
        Map<String, String> facts,
        List<CampaignPost> posts,
        List<CorrectionAudit> corrections) {
}
