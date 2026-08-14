using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace QwenLocal.Skills;

public sealed class ReadFileSkill : IQwenSkill
{
    public SkillDefinition Definition { get; } =
        new(
            "read_file",
            "Read a limited range of lines from a text/source file in the current project. Never use this to dump a large whole file.",
            new[]
            {
                new SkillParameter(
                    "path",
                    "string",
                    "File path relative to the current project root"
                ),
                new SkillParameter(
                    "start_line",
                    "integer",
                    "1-based first line to read. Defaults to 1.",
                    false
                ),
                new SkillParameter(
                    "line_count",
                    "integer",
                    "How many lines to read. Defaults to 120 and cannot exceed 160.",
                    false
                )
            }
        );

    public async Task<SkillResult> ExecuteAsync(
        JsonElement arguments,
        SkillContext context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(context.ProjectPath))
        {
            return new SkillResult(
                false,
                "",
                "No project is currently open.");
        }

        if (!arguments.TryGetProperty("path", out var pathElement))
        {
            return new SkillResult(
                false,
                "",
                "Missing required parameter: path");
        }

        var relativePath = pathElement.GetString();

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return new SkillResult(
                false,
                "",
                "File path is empty.");
        }

        var startLine = 1;
        var lineCount = 120;

        if (arguments.TryGetProperty("start_line", out var startElement) &&
            startElement.TryGetInt32(out var requestedStart))
        {
            startLine = Math.Max(1, requestedStart);
        }

        if (arguments.TryGetProperty("line_count", out var countElement) &&
            countElement.TryGetInt32(out var requestedCount))
        {
            lineCount = Math.Clamp(requestedCount, 1, 160);
        }

        try
        {
            var projectRoot =
                Path.GetFullPath(context.ProjectPath);

            var fullPath =
                Path.GetFullPath(
                    Path.Combine(projectRoot, relativePath));

            var rootWithSeparator =
                projectRoot.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (!fullPath.StartsWith(
                    rootWithSeparator,
                    StringComparison.OrdinalIgnoreCase))
            {
                return new SkillResult(
                    false,
                    "",
                    "Access outside the current project is blocked.");
            }

            if (!File.Exists(fullPath))
            {
                return new SkillResult(
                    false,
                    "",
                    $"File not found: {relativePath}");
            }

            var info = new FileInfo(fullPath);

            if (info.Length > 5 * 1024 * 1024)
            {
                return new SkillResult(
                    false,
                    "",
                    "File is too large for direct reading. Search for the relevant section first.");
            }

            var allLines =
                await File.ReadAllLinesAsync(
                    fullPath,
                    Encoding.UTF8,
                    cancellationToken);

            if (allLines.Length == 0)
            {
                return new SkillResult(
                    true,
                    $"FILE: {relativePath}\n[empty file]");
            }

            if (startLine > allLines.Length)
            {
                return new SkillResult(
                    false,
                    "",
                    $"start_line {startLine} is beyond the file length ({allLines.Length} lines).");
            }

            var zeroBasedStart = startLine - 1;

            var actualCount =
                Math.Min(
                    lineCount,
                    allLines.Length - zeroBasedStart);

            var sb = new StringBuilder();

            sb.AppendLine(
                $"FILE: {relativePath}");

            sb.AppendLine(
                $"LINES: {startLine}-{startLine + actualCount - 1} / {allLines.Length}");

            sb.AppendLine();

            for (var i = 0; i < actualCount; i++)
            {
                var number = zeroBasedStart + i + 1;

                sb.Append(number.ToString().PadLeft(5));
                sb.Append(" | ");
                sb.AppendLine(allLines[zeroBasedStart + i]);

                if (sb.Length >= 7000)
                {
                    sb.AppendLine();
                    sb.AppendLine(
                        "[output truncated - request another line range if needed]");
                    break;
                }
            }

            return new SkillResult(
                true,
                sb.ToString());
        }
        catch (Exception ex)
        {
            return new SkillResult(
                false,
                "",
                ex.Message);
        }
    }
}
