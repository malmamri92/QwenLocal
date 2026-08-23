using System.IO;
using System.Text;
using System.Text.Json;
using QwenLocal.Editing;

namespace QwenLocal.Skills;

public sealed class EditFileSkill : IQwenSkill
{
    public SkillDefinition Definition { get; } =
        new(
            "edit_file",
            "Propose a safe targeted text replacement inside a project file. This tool does NOT write the file. The user must review and approve the edit.",
            new[]
            {
                new SkillParameter(
                    "path",
                    "string",
                    "File path relative to the current project root"
                ),
                new SkillParameter(
                    "old_text",
                    "string",
                    "Exact existing text to replace. Keep it specific enough to uniquely identify the intended section."
                ),
                new SkillParameter(
                    "new_text",
                    "string",
                    "Replacement text"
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

        if (!arguments.TryGetProperty("path", out var pathElement) ||
            !arguments.TryGetProperty("old_text", out var oldElement) ||
            !arguments.TryGetProperty("new_text", out var newElement))
        {
            return new SkillResult(
                false,
                "",
                "Required parameters: path, old_text, new_text.");
        }

        var relativePath = pathElement.GetString();
        var oldText = oldElement.GetString();
        var newText = newElement.GetString();

        if (string.IsNullOrWhiteSpace(relativePath) ||
            oldText is null ||
            newText is null)
        {
            return new SkillResult(
                false,
                "",
                "Invalid edit parameters.");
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
                    "Editing outside the current project is blocked.");
            }

            if (!File.Exists(fullPath))
            {
                return new SkillResult(
                    false,
                    "",
                    $"File not found: {relativePath}");
            }

            var info = new FileInfo(fullPath);

            if (info.Length > 2 * 1024 * 1024)
            {
                return new SkillResult(
                    false,
                    "",
                    "File is larger than the 2 MB edit limit.");
            }

            var original =
                await File.ReadAllTextAsync(
                    fullPath,
                    Encoding.UTF8,
                    cancellationToken);

            string updated;

            if (oldText.Length == 0)
            {
                // Empty old_text is allowed only when the existing file
                // itself is empty. This lets the agent populate a new
                // zero-byte project document without using shell redirects.
                if (original.Length != 0)
                {
                    return new SkillResult(
                        false,
                        "",
                        "old_text may be empty only when the target file is empty.");
                }

                updated = newText;
            }
            else
            {
                var first =
                    original.IndexOf(
                        oldText,
                        StringComparison.Ordinal);

                if (first < 0)
                {
                    return new SkillResult(
                        false,
                        "",
                        "old_text was not found exactly in the file. Read the relevant section again before editing.");
                }

                var second =
                    original.IndexOf(
                        oldText,
                        first + oldText.Length,
                        StringComparison.Ordinal);

                if (second >= 0)
                {
                    return new SkillResult(
                        false,
                        "",
                        "old_text appears more than once. Use a more specific section so the edit is unambiguous.");
                }

                updated =
                    original[..first] +
                    newText +
                    original[(first + oldText.Length)..];
            }

            EditProposalStore.Current =
                new PendingEditProposal(
                    context.ProjectPath,
                    relativePath,
                    fullPath,
                    original,
                    updated,
                    oldText,
                    newText);

            if (context.AutoApplyEdits)
            {
                await EditProposalStore.ApplyAsync(
                    cancellationToken);

                EditProposalStore.Clear();

                return new SkillResult(
                    true,
                    $"Edit applied successfully: {relativePath}\n" +
                    "The file WAS changed on disk. A backup was created before writing.");
            }

            return new SkillResult(
                true,
                $"Edit proposal created for: {relativePath}\n" +
                "The file has NOT been changed. " +
                "The user must review and approve the proposal.");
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


