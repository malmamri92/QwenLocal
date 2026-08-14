using QwenLocal.Agent;
using QwenLocal.Models;
using QwenLocal.Editing;
using System.Collections.ObjectModel;

namespace QwenLocal;

public partial class MainWindow
{
    private readonly ObservableCollection<AgentActivityItem>
        _agentActivity = new();

    private QwenAgentService CreateAgentService()
    {
        return new QwenAgentService(
            Http,
            _skillRegistry,
            BaseUrl
        );
    }

    private async Task<string> RunAgentAsync(
        string prompt,
        CancellationToken cancellationToken)
    {
        Dispatcher.Invoke(() =>
        {
            _agentActivity.Clear();
        });

        var agent = CreateAgentService();

        var result = await agent.RunAsync(
            prompt,
            CurrentSkillContext,
            cancellationToken
        );

        Dispatcher.Invoke(() =>
        {
            foreach (var activity in result.Activities)
            {
                var title = activity.SkillName switch
                {
                    "search_project" => "Search Project",
                    "read_file" => "Read File",
                    _ => activity.SkillName
                };

                var detail =
                    $"{activity.Arguments}";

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
            Dispatcher.Invoke(() =>
            {
                var review =
                    new EditReviewWindow(
                        EditProposalStore.Current)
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

        return result.Content;
    }
}

