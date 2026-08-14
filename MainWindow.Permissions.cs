using QwenLocal.Permissions;
using System.Windows;

namespace QwenLocal;

public partial class MainWindow
{
    private CommandPermissionMode _commandPermissionMode =
        CommandPermissionMode.AskEveryTime;

    private void PermissionModeButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        _commandPermissionMode =
            _commandPermissionMode switch
            {
                CommandPermissionMode.AskEveryTime =>
                    CommandPermissionMode.AllowSafeCommands,

                CommandPermissionMode.AllowSafeCommands =>
                    CommandPermissionMode.FullAgent,

                _ =>
                    CommandPermissionMode.AskEveryTime
            };

        UpdatePermissionModeUi();
    }

    private void UpdatePermissionModeUi()
    {
        if (PermissionModeButton is null)
            return;

        switch (_commandPermissionMode)
        {
            case CommandPermissionMode.AskEveryTime:
                PermissionModeButton.Content =
                    "Permissions: Ask";
                PermissionModeButton.ToolTip =
                    "Every command requires approval.";
                break;

            case CommandPermissionMode.AllowSafeCommands:
                PermissionModeButton.Content =
                    "Permissions: Safe";
                PermissionModeButton.ToolTip =
                    "Known read/build/test commands can run automatically.";
                break;

            case CommandPermissionMode.FullAgent:
                PermissionModeButton.Content =
                    "Permissions: Full";
                PermissionModeButton.ToolTip =
                    "Commands run without approval.";
                break;
        }
    }
}
