package org.dminabox.service;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.regex.Pattern;
import org.dminabox.model.RuleHit;
import org.springframework.core.io.Resource;
import org.springframework.core.io.support.PathMatchingResourcePatternResolver;
import org.springframework.stereotype.Service;

/**
 * Searches the pinned, bundled Markdown SRD without sending campaign data to a remote service.
 */
@Service
public class RuleSearchService {
    private static final Pattern WORDS = Pattern.compile("[\\p{L}\\p{N}]{3,}");
    private static final Set<String> STOP_WORDS = Set.of(
            "the", "and", "for", "are", "with", "you", "your", "how", "what", "when", "can", "does");
    private final List<Section> sections;

    /**
     * Loads local Markdown passages when the application starts.
     *
     * @throws IOException if the pinned rules files cannot be read
     */
    public RuleSearchService() throws IOException {
        Resource[] resources = new PathMatchingResourcePatternResolver()
                .getResources("classpath*:srd/*.md");
        List<Section> loaded = new ArrayList<>();
        for (Resource resource : resources) {
            String text;
            try (var input = resource.getInputStream()) {
                text = new String(input.readAllBytes(), StandardCharsets.UTF_8);
            }
            loadSections(resource.getFilename(), text, loaded);
        }
        if (loaded.isEmpty()) {
            throw new IllegalStateException("The bundled SRD corpus is missing.");
        }
        sections = List.copyOf(loaded);
    }

    /**
     * Returns relevant SRD passages ordered by a local lexical score.
     *
     * @param query player's rules question
     * @param limit maximum number of passages
     * @return matching passages with source file and heading citations
     */
    public List<RuleHit> search(String query, int limit) {
        if (query == null || query.isBlank() || limit < 1) {
            return List.of();
        }
        List<String> terms = WORDS.matcher(query.toLowerCase(Locale.ROOT))
                .results()
                .map(match -> match.group())
                .filter(term -> !STOP_WORDS.contains(term))
                .distinct()
                .toList();
        if (terms.isEmpty()) {
            return List.of();
        }
        return sections.stream()
                .map(section -> score(section, query, terms))
                .filter(hit -> hit.score() > 0)
                .sorted(Comparator.comparingInt(RuleHit::score).reversed().thenComparing(RuleHit::source))
                .limit(Math.min(limit, 10))
                .toList();
    }

    private RuleHit score(Section section, String query, List<String> terms) {
        String lower = section.text().toLowerCase(Locale.ROOT);
        String lowerHeading = section.heading().toLowerCase(Locale.ROOT);
        int score = (int) terms.stream().filter(lower::contains).count()
                + (int) terms.stream().filter(lowerHeading::contains).count() * 3;
        if (lower.contains(query.toLowerCase(Locale.ROOT))) {
            score += 4;
        }
        if (score == 0) {
            return new RuleHit(section.source(), section.heading(), "", 0);
        }
        int firstTerm = terms.stream()
                .map(lower::indexOf)
                .filter(index -> index >= 0)
                .min(Integer::compareTo)
                .orElse(0);
        int start = Math.max(0, firstTerm - 180);
        int end = Math.min(section.text().length(), start + 1100);
        String excerpt = section.text().substring(start, end).replaceAll("\\s+", " ").trim();
        return new RuleHit(section.source(), section.heading(), excerpt, score);
    }

    private void loadSections(String source, String text, List<Section> result) {
        String heading = source;
        StringBuilder content = new StringBuilder();
        for (String line : text.split("\\R")) {
            if (line.matches("^#{1,6}\\s+.+")) {
                if (!content.isEmpty()) {
                    result.add(new Section(source, heading, content.toString()));
                }
                heading = line.replaceFirst("^#{1,6}\\s+", "").trim();
                content.setLength(0);
            }
            content.append(line).append('\n');
        }
        if (!content.isEmpty()) {
            result.add(new Section(source, heading, content.toString()));
        }
    }

    private record Section(String source, String heading, String text) {
    }
}
