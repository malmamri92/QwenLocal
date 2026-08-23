using System.IO;
using System.Text;
using System.Text.Json;

namespace QwenLocal.Skills;

public sealed class ListDirectorySkill : IQwenSkill
{
    private const int MaxEntriesPerCall = 250;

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
            "Inspect any opened folder. Default mode is summary and returns counts, sizes, and file types without dumping file names. " +
            "Use browse mode only when actual file/folder names are needed.",
            new[]
            {
                new SkillParameter(
                    "path",
                    "string",
                    "Folder path relative to the opened root. Use empty string for root.",
                    false
                ),
                new SkillParameter(
                    "mode",
                    "string",
                    "summary or browse. Defaults to summary.",
                    false
                ),
                new SkillParameter(
                    "max_depth",
                    "integer",
                    "Browse depth. Defaults to 1 and cannot exceed 3.",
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
            return Task.FromResult(
                new SkillResult(false, "", "No folder is currently open."));

        var relativePath = "";

        if (arguments.TryGetProperty("path", out var pathElement) &&
            pathElement.ValueKind == JsonValueKind.String)
        {
            relativePath = pathElement.GetString() ?? "";
        }

        var mode = "summary";

        if (arguments.TryGetProperty("mode", out var modeElement) &&
            modeElement.ValueKind == JsonValueKind.String)
        {
            mode = (modeElement.GetString() ?? "summary")
                .Trim()
                .ToLowerInvariant();
        }

        if (mode != "browse")
            mode = "summary";

        var maxDepth = 1;

        if (arguments.TryGetProperty("max_depth", out var depthElement) &&
            depthElement.TryGetInt32(out var requestedDepth))
        {
            maxDepth = Math.Clamp(requestedDepth, 1, 3);
        }

        try
        {
            var root = Path.GetFullPath(context.ProjectPath);

            var startPath =
                string.IsNullOrWhiteSpace(relativePath)
                    ? root
                    : Path.GetFullPath(
                        Path.Combine(root, relativePath));

            var rootWithSeparator =
                root.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (!startPath.StartsWith(
                    rootWithSeparator,
                    StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(
                    startPath,
                    root,
                    StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(
                    new SkillResult(
                        false,
                        "",
                        "Listing outside the opened folder is blocked."));
            }

            if (!Directory.Exists(startPath))
            {
                return Task.FromResult(
                    new SkillResult(
                        false,
                        "",
                        $"Folder not found: {relativePath}"));
            }

            var directories =
                Directory.EnumerateDirectories(startPath)
                    .Where(d =>
                        !IgnoredFolders.Contains(
                            Path.GetFileName(d)))
                    .ToArray();

            var files =
                Directory.EnumerateFiles(startPath)
                    .ToArray();

            long totalBytes = 0;

            foreach (var file in files)
            {
                try
                {
                    totalBytes += new FileInfo(file).Length;
                }
                catch
                {
                }
            }

            var extensionGroups =
                files
                    .GroupBy(
                        file =>
                        {
                            var ext = Path.GetExtension(file);

                            return string.IsNullOrWhiteSpace(ext)
                                ? "[no extension]"
                                : ext.ToLowerInvariant();
                        })
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key)
                    .ToArray();

            var sb = new StringBuilder();

            sb.AppendLine("FOLDER SUMMARY");
            sb.AppendLine(
                $"Path: {(string.IsNullOrWhiteSpace(relativePath) ? "(root)" : relativePath)}");

            sb.AppendLine($"Files: {files.Length}");
            sb.AppendLine($"Folders: {directories.Length}");
            sb.AppendLine(
                $"Total immediate entries: {files.Length + directories.Length}");

            sb.AppendLine(
                $"Immediate file size: {FormatBytes(totalBytes)}");

            if (extensionGroups.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine("FILE TYPES:");

                foreach (var group in extensionGroups)
                    sb.AppendLine($"{group.Key}: {group.Count()}");
            }

            // Summary mode intentionally stops here.
            if (mode == "summary")
            {
                sb.AppendLine();
                sb.AppendLine(
                    "NOTE: summary mode intentionally omitted file names. " +
                    "Use mode=browse only if names are actually needed.");

                return Task.FromResult(
                    new SkillResult(
                        true,
                        sb.ToString().TrimEnd()));
            }

            sb.AppendLine();
            sb.AppendLine("CONTENTS:");

            var entryCount = 0;
            var truncated = false;

            WriteEntries(
                startPath,
                0,
                maxDepth,
                sb,
                ref entryCount,
                ref truncated);

            if (entryCount == 0)
                sb.AppendLine("(empty folder)");

            if (truncated)
            {
                sb.AppendLine(
                    $"...[listing truncated after {MaxEntriesPerCall} entries]");
            }

            return Task.FromResult(
                new SkillResult(
                    true,
                    sb.ToString().TrimEnd()));
        }
        catch (Exception ex)
        {
            return Task.FromResult(
                new SkillResult(false, "", ex.Message));
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units =
        {
            "B", "KB", "MB", "GB", "TB"
        };

        double value = bytes;
        var unit = 0;

        while (value >= 1024 &&
               unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.##} {units[unit]}";
    }

    private static void WriteEntries(
        string directory,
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
            subdirectories =
                Directory.EnumerateDirectories(directory)
                    .Where(d =>
                        !IgnoredFolders.Contains(
                            Path.GetFileName(d)))
                    .OrderBy(Path.GetFileName);

            files =
                Directory.EnumerateFiles(directory)
                    .OrderBy(Path.GetFileName);
        }
        catch
        {
            return;
        }

        var indent =
            new string(' ', depth * 2);

        foreach (var dir in subdirectories)
        {
            if (entryCount >= MaxEntriesPerCall)
            {
                truncated = true;
                return;
            }

            sb.AppendLine(
                $"{indent}{Path.GetFileName(dir)}/");

            entryCount++;

            if (depth + 1 < maxDepth)
            {
                WriteEntries(
                    dir,
                    depth + 1,
                    maxDepth,
                    sb,
                    ref entryCount,
                    ref truncated);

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

            var info = new FileInfo(file);

            sb.AppendLine(
                $"{indent}{info.Name} ({info.Length:N0} bytes)");

            entryCount++;
        }
    }
}
