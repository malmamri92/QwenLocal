using System.Text.Json;

namespace QwenLocal.Skills;

public sealed record SkillParameter(
    string Name,
    string Type,
    string Description,
    bool Required = true
);

public sealed record SkillDefinition(
    string Name,
    string Description,
    IReadOnlyList<SkillParameter> Parameters
);

public sealed record CommandApprovalRequest(
    string Command,
    string WorkingDirectory
);

public sealed record SkillContext(
    string? ProjectPath,
    Func<CommandApprovalRequest, Task<bool>>? ApproveCommand = null,
    bool AutoApplyEdits = false
);

public sealed record SkillResult(
    bool Success,
    string Output,
    string? Error = null
);

public interface IQwenSkill
{
    SkillDefinition Definition { get; }

    Task<SkillResult> ExecuteAsync(
        JsonElement arguments,
        SkillContext context,
        CancellationToken cancellationToken = default
    );
}

