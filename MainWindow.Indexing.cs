using QwenLocal.Services;
using System.Text;

namespace QwenLocal;

public partial class MainWindow
{
    private ProjectIndexService? _projectIndex;
    private CancellationTokenSource? _indexingCts;
    private int _indexedFileCount;

    private async Task StartIndexingAsync(string projectPath)
    {
        _indexingCts?.Cancel();
        _indexingCts?.Dispose();
        _indexingCts = new CancellationTokenSource();

        try
        {
            Dispatcher.Invoke(() =>
            {
                ProjectStatsText.Text = "Indexing...";
            });

            var service = new ProjectIndexService(projectPath);

            var count = await service.RebuildAsync(
                projectPath,
                _indexingCts.Token);

            _projectIndex = service;
            _indexedFileCount = count;

            Dispatcher.Invoke(() =>
            {
                ProjectStatsText.Text = $"{count:N0} indexed";
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Dispatcher.Invoke(() =>
            {
                ProjectStatsText.Text = "Index failed";
                ChatOutput.Text +=
                    $"\n\n[Index error]\n{ex.Message}";
            });
        }
    }

    private string BuildProjectContext(string prompt)
    {
        if (_projectIndex is null)
            return "";

        try
        {
            var results = _projectIndex.Search(prompt, 8);

            if (results.Count == 0)
                return "";

            var sb = new StringBuilder();

            sb.AppendLine("Relevant project context:");
            sb.AppendLine();

            const int maxChars = 10000;

            foreach (var result in results)
            {
                if (sb.Length >= maxChars)
                    break;

                sb.AppendLine($"--- FILE: {result.FilePath} ---");

                var remaining = maxChars - sb.Length;

                if (remaining <= 0)
                    break;

                var text = result.Snippet;

                if (text.Length > remaining)
                    text = text[..remaining];

                sb.AppendLine(text);
                sb.AppendLine();
            }

            return sb.ToString();
        }
        catch
        {
            return "";
        }
    }
}
