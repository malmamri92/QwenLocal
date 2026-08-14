using System.IO;
using System.Text;
using System.Text.Json;
using QwenLocal.Services;

namespace QwenLocal.Skills;

public sealed class RunTestsSkill : IQwenSkill
{
    public SkillDefinition Definition { get; } =
        new(
            "run_tests",
            "Detect and run the project's available automated tests. Prefer this tool over manually guessing test commands.",
            Array.Empty<SkillParameter>());

    public async Task<SkillResult> ExecuteAsync(
        JsonElement arguments,
        SkillContext context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(context.ProjectPath))
            return new SkillResult(false, "", "No project is currently open.");

        var root = Path.GetFullPath(context.ProjectPath);

        var commands = DetectTestCommands(root);

        if (commands.Count == 0)
        {
            return new SkillResult(
                false,
                "",
                "No supported automated test system was detected.");
        }

        var combined = new StringBuilder();
        var allPassed = true;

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
                allPassed = false;
        }

        return new SkillResult(
            allPassed,
            combined.ToString(),
            allPassed
                ? null
                : "One or more test suites failed.");
    }

    private static List<TestStep>
        DetectTestCommands(string root)
    {
        var steps = new List<TestStep>();

        var hasPythonTests =
            Directory.Exists(
                Path.Combine(root, "tests")) ||
            File.Exists(
                Path.Combine(root, "pytest.ini")) ||
            File.Exists(
                Path.Combine(root, "pyproject.toml"));

        if (hasPythonTests)
        {
            steps.Add(
                new TestStep(
                    "Python tests",
                    "python -m pytest -q",
                    root));
        }

        var solution =
            Directory.EnumerateFiles(
                    root,
                    "*.sln",
                    SearchOption.TopDirectoryOnly)
                .FirstOrDefault();

        if (solution is not null)
        {
            steps.Add(
                new TestStep(
                    "Dotnet tests",
                    $"dotnet test \"{Path.GetFileName(solution)}\" --no-restore",
                    root));
        }
        else
        {
            var csProjects =
                Directory.EnumerateFiles(
                        root,
                        "*.csproj",
                        SearchOption.AllDirectories)
                    .Where(path =>
                        path.Contains(
                            "Test",
                            StringComparison.OrdinalIgnoreCase))
                    .Take(4)
                    .ToList();

            foreach (var project in csProjects)
            {
                steps.Add(
                    new TestStep(
                        $"Dotnet tests: {Path.GetFileName(project)}",
                        $"dotnet test \"{project}\" --no-restore",
                        root));
            }
        }

        return steps;
    }

    private sealed record TestStep(
        string Label,
        string Command,
        string WorkingDirectory);
}

