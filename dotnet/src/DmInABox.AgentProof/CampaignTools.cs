using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DmInABox.AgentProof;

/// <summary>A bounded SRD excerpt with its source citation and lexical relevance score.</summary>
public sealed record RuleHit(string Source, string Heading, string Excerpt, int Score);

/// <summary>Executes bounded dice rolls and searches the bundled, pinned SRD corpus.</summary>
public sealed class CampaignTools : IRestrictedTools
{
    private static readonly Regex Words = new(@"[\p{L}\p{N}]{3,}", RegexOptions.CultureInvariant);
    private static readonly Regex Heading = new(@"^#{1,6}\s+.+", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
        { "the", "and", "for", "are", "with", "you", "your", "how", "what", "when", "can", "does" };
    private readonly IReadOnlyList<Section> sections;

    /// <summary>Loads the pinned Markdown corpus from its directory.</summary>
    public CampaignTools(string corpusDirectory)
    {
        var loaded = new List<Section>();
        foreach (var path in Directory.EnumerateFiles(corpusDirectory, "*.md").Order(StringComparer.Ordinal))
        {
            var source = Path.GetFileName(path);
            var heading = source;
            var text = new System.Text.StringBuilder();
            foreach (var line in File.ReadLines(path))
            {
                if (Heading.IsMatch(line))
                {
                    if (text.Length > 0)
                        loaded.Add(new Section(source, heading, text.ToString()));
                    heading = Regex.Replace(line, @"^#{1,6}\s+", "").Trim();
                    text.Clear();
                }
                text.Append(line).Append('\n');
            }
            if (text.Length > 0)
                loaded.Add(new Section(source, heading, text.ToString()));
        }
        if (loaded.Count == 0)
            throw new InvalidOperationException("The bundled SRD corpus is missing.");
        sections = loaded;
    }

    /// <inheritdoc />
    public Task<string> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DurableToolLoop.Validate(new ModelStep(null, [call]), 0, 0);
        using var document = JsonDocument.Parse(call.Arguments);
        var args = document.RootElement;
        if (call.Name == "rollDice")
        {
            var formula = args.GetProperty("formula").GetString()!.Replace(" ", "").ToLowerInvariant();
            var match = DurableToolLoop.Formula.Match(formula);
            var count = int.Parse(match.Groups[1].Value);
            var sides = int.Parse(match.Groups[2].Value);
            var modifier = match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0;
            var dice = Enumerable.Range(0, count).Select(_ => RandomNumberGenerator.GetInt32(1, sides + 1)).ToArray();
            return Task.FromResult(JsonSerializer.Serialize(new
            {
                formula, reason = args.GetProperty("reason").GetString(), dice, total = dice.Sum() + modifier
            }));
        }
        var query = args.GetProperty("query").GetString()!;
        return Task.FromResult(JsonSerializer.Serialize(Search(query, 5), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    /// <summary>Searches the pinned local corpus and returns at most ten cited passages.</summary>
    public IReadOnlyList<RuleHit> Search(string? query, int limit)
    {
        if (string.IsNullOrWhiteSpace(query) || limit < 1)
            return [];
        var lowerQuery = query.ToLowerInvariant();
        var terms = Words.Matches(lowerQuery).Select(match => match.Value)
            .Where(term => !StopWords.Contains(term)).Distinct(StringComparer.Ordinal).ToArray();
        if (terms.Length == 0)
            return [];
        return sections.Select(section =>
            {
                var lower = section.Text.ToLowerInvariant();
                var heading = section.Heading.ToLowerInvariant();
                var score = terms.Count(lower.Contains) + terms.Count(heading.Contains) * 3 +
                    (lower.Contains(lowerQuery, StringComparison.Ordinal) ? 4 : 0);
                var first = terms.Select(term => lower.IndexOf(term, StringComparison.Ordinal))
                    .Where(index => index >= 0).DefaultIfEmpty(0).Min();
                var start = Math.Max(0, first - 180);
                var excerpt = Regex.Replace(section.Text.Substring(start, Math.Min(1100, section.Text.Length - start)),
                    @"\s+", " ").Trim();
                return new RuleHit(section.Source, section.Heading, excerpt, score);
            })
            .Where(hit => hit.Score > 0)
            .OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Source, StringComparer.Ordinal)
            .Take(Math.Min(limit, 10)).ToArray();
    }

    private sealed record Section(string Source, string Heading, string Text);
}
