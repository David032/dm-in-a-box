package org.dminabox.web;

import jakarta.validation.Valid;
import jakarta.validation.constraints.Max;
import jakarta.validation.constraints.Min;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.Size;
import java.util.List;
import java.util.UUID;
import org.dminabox.model.CampaignView;
import org.dminabox.service.CampaignService;
import org.dminabox.service.RuleSearchService;
import org.springframework.stereotype.Controller;
import org.springframework.ui.Model;
import org.springframework.validation.BindingResult;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.ModelAttribute;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.ResponseBody;
import org.springframework.web.servlet.mvc.support.RedirectAttributes;

/**
 * Renders the private forum and accepts validated, CSRF-protected player actions.
 */
@Controller
public class CampaignController {
    private final CampaignService campaigns;
    private final RuleSearchService rules;

    /**
     * Creates the server-rendered campaign endpoints.
     *
     * @param campaigns persistent campaign operations
     * @param rules local SRD search
     */
    public CampaignController(CampaignService campaigns, RuleSearchService rules) {
        this.campaigns = campaigns;
        this.rules = rules;
    }

    /**
     * Shows character setup before the first campaign and the forum afterwards.
     *
     * @param query optional rules lookup query
     * @param model view attributes
     * @return the setup or campaign page
     */
    @GetMapping("/")
    public String home(@RequestParam(name = "q", required = false) String query, Model model) {
        if (!campaigns.hasCampaign()) {
            return "redirect:/setup";
        }
        CampaignView campaign = campaigns.getCampaignView();
        model.addAttribute("campaign", campaign);
        model.addAttribute("actionKey", UUID.randomUUID().toString());
        model.addAttribute("correctionKey", UUID.randomUUID().toString());
        model.addAttribute("ruleQuery", query == null ? "" : query);
        model.addAttribute("ruleHits", query == null || query.isBlank() ? List.of() : rules.search(query, 8));
        return "campaign";
    }

    /**
     * Supplies an authenticated snapshot for status polling without reloading open forms.
     *
     * @return current campaign state
     */
    @GetMapping("/status")
    @ResponseBody
    public CampaignView status() {
        return campaigns.getCampaignView();
    }

    /**
     * Displays the guided character setup form.
     *
     * @param model view attributes
     * @return the setup page or campaign redirect
     */
    @GetMapping("/setup")
    public String setup(Model model) {
        if (campaigns.hasCampaign()) {
            return "redirect:/";
        }
        model.addAttribute("form", new SetupForm());
        return "setup";
    }

    /**
     * Creates the sole campaign and its initial character.
     *
     * @param form validated setup fields
     * @param errors bean-validation errors
     * @param redirects flash-message support
     * @return redirect to the forum or setup form
     */
    @PostMapping("/setup")
    public String createCampaign(
            @Valid @ModelAttribute("form") SetupForm form,
            BindingResult errors,
            RedirectAttributes redirects) {
        if (errors.hasErrors()) {
            return "setup";
        }
        try {
            campaigns.createCampaign(form.campaignName, form.characterName, form.species, form.className, form.hitPoints);
            return "redirect:/";
        } catch (IllegalArgumentException | IllegalStateException exception) {
            redirects.addFlashAttribute("error", exception.getMessage());
            return "redirect:/setup";
        }
    }

    /**
     * Accepts an idempotent player post.
     *
     * @param form validated action input
     * @param errors bean-validation errors
     * @param redirects flash-message support
     * @return redirect back to the chronological forum
     */
    @PostMapping("/actions")
    public String submitAction(
            @Valid @ModelAttribute("form") ActionForm form,
            BindingResult errors,
            RedirectAttributes redirects) {
        if (errors.hasErrors()) {
            redirects.addFlashAttribute("error", "Actions must contain between 1 and 4000 characters.");
            return "redirect:/";
        }
        try {
            campaigns.submitPlayerAction(form.idempotencyKey, form.content);
        } catch (IllegalArgumentException | IllegalStateException exception) {
            redirects.addFlashAttribute("error", exception.getMessage());
        }
        return "redirect:/";
    }

    /**
     * Enqueues a player correction as an ordered and auditable action.
     *
     * @param form validated correction fields
     * @param errors bean-validation errors
     * @param redirects flash-message support
     * @return redirect back to the forum
     */
    @PostMapping("/corrections")
    public String submitCorrection(
            @Valid @ModelAttribute("form") CorrectionForm form,
            BindingResult errors,
            RedirectAttributes redirects) {
        if (errors.hasErrors()) {
            redirects.addFlashAttribute("error", "Complete the correction fields and keep each value within its limit.");
            return "redirect:/";
        }
        try {
            campaigns.submitCorrection(form.idempotencyKey, form.field, form.value, form.reason);
        } catch (IllegalArgumentException | IllegalStateException exception) {
            redirects.addFlashAttribute("error", exception.getMessage());
        }
        return "redirect:/";
    }

    /**
     * Retries a failed action while retaining its original journal entries.
     *
     * @param actionId failed action identifier
     * @param redirects flash-message support
     * @return redirect back to the forum
     */
    @PostMapping("/actions/{actionId}/retry")
    public String retryAction(@PathVariable UUID actionId, RedirectAttributes redirects) {
        try {
            campaigns.retryAction(actionId);
        } catch (IllegalArgumentException exception) {
            redirects.addFlashAttribute("error", exception.getMessage());
        }
        return "redirect:/";
    }

    /**
     * Form fields for the one-time character setup.
     */
    public static class SetupForm {
        @NotBlank
        @Size(max = 100)
        private String campaignName = "A New Adventure";

        @NotBlank
        @Size(max = 100)
        private String characterName;

        @NotBlank
        @Size(max = 80)
        private String species;

        @NotBlank
        @Size(max = 80)
        private String className;

        @Min(1)
        @Max(1000)
        private int hitPoints = 10;

        /**
         * Creates an empty setup form with a suggested campaign title and hit-point value.
         */
        public SetupForm() {
        }

        /**
         * Gets the campaign title.
         *
         * @return campaign title
         */
        public String getCampaignName() {
            return campaignName;
        }

        /**
         * Sets the campaign title.
         *
         * @param campaignName campaign title
         */
        public void setCampaignName(String campaignName) {
            this.campaignName = campaignName;
        }

        /**
         * Gets the character name.
         *
         * @return character name
         */
        public String getCharacterName() {
            return characterName;
        }

        /**
         * Sets the character name.
         *
         * @param characterName character name
         */
        public void setCharacterName(String characterName) {
            this.characterName = characterName;
        }

        /**
         * Gets the character species.
         *
         * @return species
         */
        public String getSpecies() {
            return species;
        }

        /**
         * Sets the character species.
         *
         * @param species species
         */
        public void setSpecies(String species) {
            this.species = species;
        }

        /**
         * Gets the character class.
         *
         * @return class name
         */
        public String getClassName() {
            return className;
        }

        /**
         * Sets the character class.
         *
         * @param className class name
         */
        public void setClassName(String className) {
            this.className = className;
        }

        /**
         * Gets the starting hit points.
         *
         * @return starting hit points
         */
        public int getHitPoints() {
            return hitPoints;
        }

        /**
         * Sets the starting hit points.
         *
         * @param hitPoints starting hit points
         */
        public void setHitPoints(int hitPoints) {
            this.hitPoints = hitPoints;
        }
    }

    /**
     * Form fields for a player-authored campaign action.
     */
    public static class ActionForm {
        @NotBlank
        @Size(max = 100)
        private String idempotencyKey;

        @NotBlank
        @Size(max = 4000)
        private String content;

        /**
         * Creates an empty player action form.
         */
        public ActionForm() {
        }

        /**
         * Gets the idempotency key.
         *
         * @return client-generated key
         */
        public String getIdempotencyKey() {
            return idempotencyKey;
        }

        /**
         * Sets the idempotency key.
         *
         * @param idempotencyKey client-generated key
         */
        public void setIdempotencyKey(String idempotencyKey) {
            this.idempotencyKey = idempotencyKey;
        }

        /**
         * Gets the player action text.
         *
         * @return action text
         */
        public String getContent() {
            return content;
        }

        /**
         * Sets the player action text.
         *
         * @param content action text
         */
        public void setContent(String content) {
            this.content = content;
        }
    }

    /**
     * Form fields for an explicit, auditable state correction.
     */
    public static class CorrectionForm {
        @NotBlank
        @Size(max = 100)
        private String idempotencyKey;

        @NotBlank
        @Size(max = 40)
        private String field;

        @NotBlank
        @Size(max = 500)
        private String value;

        @NotBlank
        @Size(max = 500)
        private String reason;

        /**
         * Creates an empty correction form.
         */
        public CorrectionForm() {
        }

        /**
         * Gets the idempotency key.
         *
         * @return client-generated key
         */
        public String getIdempotencyKey() {
            return idempotencyKey;
        }

        /**
         * Sets the idempotency key.
         *
         * @param idempotencyKey client-generated key
         */
        public void setIdempotencyKey(String idempotencyKey) {
            this.idempotencyKey = idempotencyKey;
        }

        /**
         * Gets the corrected field name.
         *
         * @return field name
         */
        public String getField() {
            return field;
        }

        /**
         * Sets the corrected field name.
         *
         * @param field field name
         */
        public void setField(String field) {
            this.field = field;
        }

        /**
         * Gets the desired corrected value.
         *
         * @return corrected value
         */
        public String getValue() {
            return value;
        }

        /**
         * Sets the desired corrected value.
         *
         * @param value corrected value
         */
        public void setValue(String value) {
            this.value = value;
        }

        /**
         * Gets the explanation for the correction.
         *
         * @return correction reason
         */
        public String getReason() {
            return reason;
        }

        /**
         * Sets the explanation for the correction.
         *
         * @param reason correction reason
         */
        public void setReason(String reason) {
            this.reason = reason;
        }
    }
}
