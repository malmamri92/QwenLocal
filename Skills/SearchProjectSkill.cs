using System;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QwenLocal.Services;

namespace QwenLocal.Skills;

public sealed class SearchProjectSkill : IQwenSkill
{
    public SkillDefinition Definition { get; } =
        new(
            "search_project",
            "Search the current project's index. Returns a small set of relevant code/text excerpts. Use this before read_file when you do not know the exact file.",
            new[]
            {
                new SkillParameter(
                    "query",
                    "string",
                    "Specific code symbol, feature, error, file purpose, or concept to search for"
                ),
                new SkillParameter(
                    "limit",
                    "integer",
                    "Number of search results. Usually 3 or 4.",
                    false
                )
            }
        );

    public Task<SkillResult> ExecuteAsync(
        JsonElement arguments,
        SkillContext context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(context.ProjectPath))
        {
            return Task.FromResult(
                new SkillResult(false, "", "No project is currently open."));
        }

        if (!arguments.TryGetProperty("query", out var queryElement))
        {
            return Task.FromResult(
                new SkillResult(false, "", "Missing required parameter: query"));
        }

        var query = queryElement.GetString();

        if (string.IsNullOrWhiteSpace(query))
        {
            return Task.FromResult(
                new SkillResult(false, "", "Search query is empty."));
        }

        var limit = 4;

        if (arguments.TryGetProperty("limit", out var limitElement) &&
            limitElement.TryGetInt32(out var requestedLimit))
        {
            limit = Math.Clamp(requestedLimit, 1, 6);
        }

        try
        {
            var index = new ProjectIndexService(context.ProjectPath);
            var results = index.Search(query, limit);

            if (results.Count == 0)
            {
                return Task.FromResult(
                    new SkillResult(true, "No matching project content was found."));
            }

            var sb = new StringBuilder();

            foreach (var result in results)
            {
                var excerpt = result.Snippet ?? "";

                if (excerpt.Length > 1800)
                {
                    excerpt =
                        excerpt[..1800] +
                        "\n...[excerpt truncated]";
                }

                sb.AppendLine($"FILE: {result.FilePath}");
                sb.AppendLine(excerpt);
                sb.AppendLine();
            }

            return Task.FromResult(
                new SkillResult(true, sb.ToString().Trim()));
        }
        catch (Exception ex)
        {
            return Task.FromResult(
                new SkillResult(false, "", ex.Message));
        }
    }
}
