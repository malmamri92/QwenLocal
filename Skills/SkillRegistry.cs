using System.Text.Json;

namespace QwenLocal.Skills;

public sealed class SkillRegistry
{
    private readonly Dictionary<string, IQwenSkill> _skills =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<IQwenSkill> Skills =>
        _skills.Values;

    public void Register(IQwenSkill skill)
    {
        _skills[skill.Definition.Name] = skill;
    }

    public bool TryGet(
        string name,
        out IQwenSkill? skill)
    {
        return _skills.TryGetValue(name, out skill);
    }

    public async Task<SkillResult> ExecuteAsync(
        string name,
        JsonElement arguments,
        SkillContext context,
        CancellationToken cancellationToken = default)
    {
        if (!TryGet(name, out var skill) || skill is null)
        {
            return new SkillResult(
                false,
                "",
                $"Unknown skill: {name}"
            );
        }

        return await skill.ExecuteAsync(
            arguments,
            context,
            cancellationToken
        );
    }
}
