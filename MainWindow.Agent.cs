using QwenLocal.Agent;
using QwenLocal.Models;
using QwenLocal.Editing;
using System.Collections.ObjectModel;
using System.Text.Json;

namespace QwenLocal;

public partial class MainWindow
{
    private readonly ObservableCollection<AgentActivityItem>
        _agentActivity = new();

    private async Task<string> RunAgentAsync(
        string prompt,
        CancellationToken cancellationToken)
    {
        Dispatcher.Invoke(() =>
        {
            _agentActivity.Clear();
        });

        if (_agentBackendClient is null)
        {
            return "Qwen-Agent backend ط؛ظٹط± ط¬ط§ظ‡ط² ط¨ط¹ط¯. ط­ط§ظˆظ„ ظ…ط±ط© ط£ط®ط±ظ‰ ط¨ط¹ط¯ ظ‚ظ„ظٹظ„.";
        }

        var result = await _agentBackendClient.RunAsync(
            prompt,
            cancellationToken
        );

        Dispatcher.Invoke(() =>
        {
            foreach (var activity in result.Activities)
            {
                var title = activity.SkillName switch
                {
                    "list_directory" => "List Directory",
                    "search_project" => "Search Project",
                    "read_file" => "Read File",
                    "edit_file" => "Propose Edit",
                    "run_command" => "Run Command",
                    "build_project" => "Build",
                    "run_tests" => "Run Tests",
                    _ => activity.SkillName
                };

                var detail = DescribeToolTarget(
                    activity.SkillName,
                    activity.Arguments);

                _agentActivity.Add(
                    new AgentActivityItem(
                        title,
                        detail,
                        activity.Success
                    )
                );
            }
        });

        if (EditProposalStore.Current is not null)
        {
            if (_commandPermissionMode ==
                QwenLocal.Permissions.CommandPermissionMode.FullAgent)
            {
                // Full Agent mode: apply the pending edit automatically.
                // EditProposalStore.ApplyAsync creates a backup first.
                await EditProposalStore.ApplyAsync(
                    cancellationToken);

                EditProposalStore.Clear();

                if (!string.IsNullOrWhiteSpace(_projectPath))
                {
                    _ = StartIndexingAsync(_projectPath);
                }
            }
            else
            {
                Dispatcher.Invoke(() =>
                {
                    var review =
                        new EditReviewWindow(
                            EditProposalStore.Current!)
                        {
                            Owner = this
                        };

                    var approved =
                        review.ShowDialog() == true;

                    if (approved &&
                        !string.IsNullOrWhiteSpace(_projectPath))
                    {
                        _ = StartIndexingAsync(_projectPath);
                    }
                });
            }
        }

        return result.Content;
    }

    /// <summary>
    /// Pulls the file/folder/query the tool call actually touched out of its
    /// raw JSON arguments, so Agent Activity shows what was explored instead
    /// of a raw arguments blob.
    /// </summary>
    private static string DescribeToolTarget(
        string skillName,
        string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(
                string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);

            var root = doc.RootElement;

            string? Get(string name) =>
                root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
                    ? el.GetString()
                    : null;

            switch (skillName)
            {
                case "list_directory":
                    var listPath = Get("path");
                    return string.IsNullOrWhiteSpace(listPath)
                        ? "(project root)"
                        : listPath;

                case "read_file":
                    var readPath = Get("path") ?? "?";
                    var start = root.TryGetProperty("start_line", out var s) ? s.ToString() : "1";
                    var count = root.TryGetProperty("line_count", out var c) ? c.ToString() : "120";
                    return $"{readPath} (lines {start}-{int.Parse(start) + int.Parse(count) - 1})";

                case "search_project":
                    return $"\"{Get("query") ?? "?"}\"";

                case "edit_file":
                    return Get("path") ?? "?";

                case "run_command":
                    return Get("command") ?? "?";

                default:
                    return "(project root)";
            }
        }
        catch
        {
            return argumentsJson;
        }
    }
}

