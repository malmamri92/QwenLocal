using System.IO;
using System.Text;
using System.Text.Json;

namespace QwenLocal.Skills;

/// <summary>
/// Gives the agent a real way to explore an unfamiliar project's structure
/// before reading files, instead of guessing paths or falling back to
/// run_command with a shell listing command.
/// </summary>
public sealed class ListDirectorySkill : IQwenSkill
{
    private const int MaxEntriesPerCall = 400;

    private static readonly HashSet<string> IgnoredFolders =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", ".idea", ".vscode",
            "bin", "obj", "node_modules", "__pycache__",
            ".pytest_cache", ".ruff_cache", ".mypy_cache",
            ".cache", "dist", "build"
        };

    public SkillDefinition Definition { get; } =
        new(
            "list_directory",
            "List the files and subfolders inside a folder of the current project, up to a depth limit. " +
            "Always call this before read_file when you have not yet explored the project's structure - " +
            "it is the correct way to discover what a project contains and where its entry points, " +
            "manifests, and documentation live. Do not use run_command for directory listings.",
            new[]
            {
                new SkillParameter(
                    "path",
                    "string",
                    "Folder path relative to the project root. Use \"\" or omit for the project root.",
                    false
                ),
                new SkillParameter(
                    "max_depth",
                    "integer",
                    "How many folder levels to descend. Defaults to 2, cannot exceed 3.",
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

        var relativePath = "";

        if (arguments.TryGetProperty("path", out var pathElement) &&
            pathElement.ValueKind == JsonValueKind.String)
        {
            relativePath = pathElement.GetString() ?? "";
        }

        var maxDepth = 2;

        if (arguments.TryGetProperty("max_depth", out var depthElement) &&
            depthElement.TryGetInt32(out var requestedDepth))
        {
            maxDepth = Math.Clamp(requestedDepth, 1, 3);
        }

        try
        {
            var projectRoot = Path.GetFullPath(context.ProjectPath);

            var startPath = string.IsNullOrWhiteSpace(relativePath)
                ? projectRoot
                : Path.GetFullPath(Path.Combine(projectRoot, relativePath));

            var rootWithSeparator =
                projectRoot.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (!startPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(startPath, projectRoot, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(
                    new SkillResult(false, "", "Listing outside the current project is blocked."));
            }

            if (!Directory.Exists(startPath))
            {
                return Task.FromResult(
                    new SkillResult(false, "", $"Folder not found: {relativePath}"));
            }

            var sb = new StringBuilder();
            var entryCount = 0;
            var truncated = false;

            sb.AppendLine(
                $"STRUCTURE of {(string.IsNullOrWhiteSpace(relativePath) ? "(project root)" : relativePath)}:");

            WriteEntries(startPath, projectRoot, 0, maxDepth, sb, ref entryCount, ref truncated);

            if (entryCount == 0)
            {
                sb.AppendLine("(empty folder)");
            }

            if (truncated)
            {
                sb.AppendLine(
                    $"...[listing truncated after {MaxEntriesPerCall} entries - call again with a narrower path]");
            }

            return Task.FromResult(
                new SkillResult(true, sb.ToString().TrimEnd()));
        }
        catch (Exception ex)
        {
            return Task.FromResult(
                new SkillResult(false, "", ex.Message));
        }
    }

    private static void WriteEntries(
        string directory,
        string projectRoot,
        int depth,
        int maxDepth,
        StringBuilder sb,
        ref int entryCount,
        ref bool truncated)
    {
        if (truncated)
            return;

        IEnumerable<string> subdirectories;
        IEnumerable<string> files;

        try
        {
            subdirectories = Directory.EnumerateDirectories(directory).OrderBy(Path.GetFileName);
            files = Directory.EnumerateFiles(directory).OrderBy(Path.GetFileName);
        }
        catch
        {
            return;
        }

        var indent = new string(' ', depth * 2);

        foreach (var dir in subdirectories)
        {
            var name = Path.GetFileName(dir);

            if (IgnoredFolders.Contains(name))
                continue;

            if (entryCount >= MaxEntriesPerCall)
            {
                truncated = true;
                return;
            }

            sb.AppendLine($"{indent}{name}/");
            entryCount++;

            if (depth + 1 < maxDepth)
            {
                WriteEntries(dir, projectRoot, depth + 1, maxDepth, sb, ref entryCount, ref truncated);

                if (truncated)
                    return;
            }
        }

        foreach (var file in files)
        {
            if (entryCount >= MaxEntriesPerCall)
            {
                truncated = true;
                return;
            }

            var name = Path.GetFileName(file);
            var size = new FileInfo(file).Length;

            sb.AppendLine($"{indent}{name} ({size:N0} bytes)");
            entryCount++;
        }
    }
}
