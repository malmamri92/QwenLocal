using System.IO;
using System.Text;
using System.Text.Json;
using QwenLocal.Services;

namespace QwenLocal.Skills;

public sealed class BuildProjectSkill : IQwenSkill
{
    public SkillDefinition Definition { get; } =
        new(
            "build_project",
            "Detect the current project's build system and build it. Prefer this tool over manually inventing build commands.",
            Array.Empty<SkillParameter>());

    public async Task<SkillResult> ExecuteAsync(
        JsonElement arguments,
        SkillContext context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(context.ProjectPath))
            return new SkillResult(false, "", "No project is currently open.");

        var root = Path.GetFullPath(context.ProjectPath);

        var commands = DetectBuildCommands(root);

        if (commands.Count == 0)
        {
            return new SkillResult(
                false,
                "",
                "No supported build system was detected.");
        }

        var combined = new StringBuilder();

        foreach (var command in commands)
        {
            var result =
                await DevelopmentCommandExecutor.ExecuteAsync(
                    command.Command,
                    command.WorkingDirectory,
                    context.ApproveCommand,
                    cancellationToken);

            combined.AppendLine(
                $"=== {command.Label} ===");

            combined.AppendLine(
                result.Success
                    ? result.Output
                    : result.Error ?? result.Output);

            combined.AppendLine();

            if (!result.Success)
            {
                return new SkillResult(
                    false,
                    combined.ToString(),
                    $"Build step failed: {command.Label}");
            }
        }

        return new SkillResult(
            true,
            combined.ToString());
    }

    private static List<BuildStep>
        DetectBuildCommands(string root)
    {
        var steps = new List<BuildStep>();

        var solution =
            Directory.EnumerateFiles(
                    root,
                    "*.sln",
                    SearchOption.TopDirectoryOnly)
                .FirstOrDefault();

        if (solution is not null)
        {
            steps.Add(
                new BuildStep(
                    "Dotnet solution",
                    $"dotnet build \"{Path.GetFileName(solution)}\"",
                    root));

            return steps;
        }

        var rootProject =
            Directory.EnumerateFiles(
                    root,
                    "*.csproj",
                    SearchOption.TopDirectoryOnly)
                .FirstOrDefault();

        if (rootProject is not null)
        {
            steps.Add(
                new BuildStep(
                    "Dotnet project",
                    $"dotnet build \"{Path.GetFileName(rootProject)}\"",
                    root));
        }

        var packageJson =
            Path.Combine(root, "package.json");

        if (File.Exists(packageJson))
        {
            try
            {
                var json =
                    File.ReadAllText(packageJson);

                if (json.Contains(
                        "\"build\"",
                        StringComparison.OrdinalIgnoreCase))
                {
                    steps.Add(
                        new BuildStep(
                            "Node build",
                            "npm run build",
                            root));
                }
            }
            catch
            {
            }
        }

        var pyproject =
            Path.Combine(root, "pyproject.toml");

        if (File.Exists(pyproject))
        {
            steps.Add(
                new BuildStep(
                    "Python syntax check",
                    "python -m compileall -q .",
                    root));
        }

        return steps;
    }

    private sealed record BuildStep(
        string Label,
        string Command,
        string WorkingDirectory);
}

