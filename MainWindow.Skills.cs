using QwenLocal.Permissions;
using QwenLocal.Skills;

namespace QwenLocal;

public partial class MainWindow
{
    private readonly SkillRegistry _skillRegistry =
        CreateSkillRegistry();

    private static SkillRegistry CreateSkillRegistry()
    {
        var registry = new SkillRegistry();

        registry.Register(
            new ListDirectorySkill());

        registry.Register(
            new SearchProjectSkill());

        registry.Register(
            new ReadFileSkill());

        registry.Register(
            new EditFileSkill());

        registry.Register(
            new RunCommandSkill());

        registry.Register(
            new BuildProjectSkill());

        registry.Register(
            new RunTestsSkill());

        return registry;
    }

    private SkillContext CurrentSkillContext =>
        new(
            _projectPath,
            ApproveCommandAsync,
            _commandPermissionMode ==
                CommandPermissionMode.FullAgent);

    private Task<bool> ApproveCommandAsync(
        CommandApprovalRequest request)
    {
        if (CommandPermissionPolicy.CanAutoApprove(
                request.Command,
                _commandPermissionMode))
        {
            return Task.FromResult(true);
        }

        var tcs =
            new TaskCompletionSource<bool>();

        Dispatcher.Invoke(() =>
        {
            var window =
                new CommandReviewWindow(request)
                {
                    Owner = this
                };

            var approved =
                window.ShowDialog() == true;

            tcs.SetResult(approved);
        });

        return tcs.Task;
    }
}


