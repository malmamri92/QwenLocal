using System.IO;
using System.Text.Json;
using QwenLocal.Services;

namespace QwenLocal.Skills;

public sealed class RunCommandSkill : IQwenSkill
{
    public SkillDefinition Definition { get; } =
        new(
            "run_command",
            "Run an explicit development command inside the current project. Use when no more specific tool exists.",
            new[]
            {
                new SkillParameter(
                    "command",
                    "string",
                    "Exact command to execute")
            });

    public async Task<SkillResult> ExecuteAsync(
        JsonElement arguments,
        SkillContext context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(context.ProjectPath))
            return new SkillResult(false, "", "No project is currently open.");

        if (!arguments.TryGetProperty(
                "command",
                out var commandElement))
        {
            return new SkillResult(false, "", "Missing required parameter: command");
        }

        var command = commandElement.GetString();

        if (string.IsNullOrWhiteSpace(command))
            return new SkillResult(false, "", "Command is empty.");

        return await DevelopmentCommandExecutor.ExecuteAsync(
            command,
            Path.GetFullPath(context.ProjectPath),
            context.ApproveCommand,
            cancellationToken);
    }
}

