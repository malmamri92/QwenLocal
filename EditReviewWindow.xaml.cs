using QwenLocal.Editing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QwenLocal;

public partial class EditReviewWindow : Window
{
    private readonly PendingEditProposal _proposal;

    public bool Applied { get; private set; }

    public EditReviewWindow(
        PendingEditProposal proposal)
    {
        InitializeComponent();

        _proposal = proposal;

        FilePathText.Text =
            proposal.RelativePath;

        BuildDiff();
    }

    private void BuildDiff()
    {
        DiffPanel.Children.Clear();

        var originalLines =
            NormalizeLines(
                _proposal.OriginalText);

        var updatedLines =
            NormalizeLines(
                _proposal.UpdatedText);

        var oldLines =
            NormalizeLines(
                _proposal.OldText);

        var newLines =
            NormalizeLines(
                _proposal.NewText);

        var oldStart =
            FindSequence(
                originalLines,
                oldLines);

        var newStart =
            FindSequence(
                updatedLines,
                newLines);

        if (oldStart < 0 || newStart < 0)
        {
            AddHeader("BEFORE", "#F87171");

            foreach (var line in oldLines)
                AddLine("- ", line, "#3F151B", "#FCA5A5");

            AddSpacer();

            AddHeader("AFTER", "#4ADE80");

            foreach (var line in newLines)
                AddLine("+ ", line, "#12321F", "#86EFAC");

            return;
        }

        const int contextLines = 6;

        var beforeContextStart =
            Math.Max(
                0,
                oldStart - contextLines);

        for (var i = beforeContextStart;
             i < oldStart;
             i++)
        {
            AddLine(
                "  ",
                originalLines[i],
                "#0F1319",
                "#9CA3AF",
                i + 1);
        }

        foreach (var line in oldLines)
        {
            AddLine(
                "- ",
                line,
                "#3A141A",
                "#FCA5A5");
        }

        foreach (var line in newLines)
        {
            AddLine(
                "+ ",
                line,
                "#12351F",
                "#86EFAC");
        }

        var afterStart =
            oldStart + oldLines.Length;

        var afterEnd =
            Math.Min(
                originalLines.Length,
                afterStart + contextLines);

        for (var i = afterStart;
             i < afterEnd;
             i++)
        {
            AddLine(
                "  ",
                originalLines[i],
                "#0F1319",
                "#9CA3AF",
                i + 1);
        }
    }

    private static string[]
        NormalizeLines(string text)
    {
        return text
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n');
    }

    private static int FindSequence(
        string[] source,
        string[] target)
    {
        if (target.Length == 0 ||
            source.Length < target.Length)
            return -1;

        for (var i = 0;
             i <= source.Length - target.Length;
             i++)
        {
            var match = true;

            for (var j = 0;
                 j < target.Length;
                 j++)
            {
                if (!string.Equals(
                        source[i + j],
                        target[j],
                        StringComparison.Ordinal))
                {
                    match = false;
                    break;
                }
            }

            if (match)
                return i;
        }

        return -1;
    }

    private void AddHeader(
        string text,
        string color)
    {
        DiffPanel.Children.Add(
            new TextBlock
            {
                Text = text,
                Foreground =
                    BrushFrom(color),
                FontSize = 11,
                FontWeight =
                    FontWeights.SemiBold,
                Margin =
                    new Thickness(
                        8, 8, 8, 6)
            });
    }

    private void AddSpacer()
    {
        DiffPanel.Children.Add(
            new Border
            {
                Height = 12
            });
    }

    private void AddLine(
        string prefix,
        string text,
        string background,
        string foreground,
        int? lineNumber = null)
    {
        var grid =
            new Grid
            {
                Background =
                    BrushFrom(background),
                Margin =
                    new Thickness(
                        0, 1, 0, 0)
            };

        grid.ColumnDefinitions.Add(
            new ColumnDefinition
            {
                Width =
                    new GridLength(60)
            });

        grid.ColumnDefinitions.Add(
            new ColumnDefinition
            {
                Width =
                    GridLength.Auto
            });

        grid.ColumnDefinitions.Add(
            new ColumnDefinition
            {
                Width =
                    new GridLength(
                        1,
                        GridUnitType.Star)
            });

        var number =
            new TextBlock
            {
                Text =
                    lineNumber?.ToString() ?? "",
                Foreground =
                    BrushFrom("#657184"),
                FontFamily =
                    new FontFamily("Consolas"),
                FontSize = 12,
                Padding =
                    new Thickness(
                        8, 4, 8, 4),
                HorizontalAlignment =
                    HorizontalAlignment.Right
            };

        Grid.SetColumn(
            number,
            0);

        grid.Children.Add(
            number);

        var marker =
            new TextBlock
            {
                Text = prefix,
                Foreground =
                    BrushFrom(foreground),
                FontFamily =
                    new FontFamily("Consolas"),
                FontSize = 13,
                Padding =
                    new Thickness(
                        4, 4, 2, 4)
            };

        Grid.SetColumn(
            marker,
            1);

        grid.Children.Add(
            marker);

        var content =
            new TextBlock
            {
                Text = text,
                Foreground =
                    BrushFrom(foreground),
                FontFamily =
                    new FontFamily("Consolas"),
                FontSize = 13,
                Padding =
                    new Thickness(
                        2, 4, 8, 4),
                TextWrapping =
                    TextWrapping.NoWrap
            };

        Grid.SetColumn(
            content,
            2);

        grid.Children.Add(
            content);

        DiffPanel.Children.Add(
            grid);
    }

    private static SolidColorBrush
        BrushFrom(string hex)
    {
        return new SolidColorBrush(
            (Color)ColorConverter
                .ConvertFromString(hex));
    }

    private async void Apply_Click(
        object sender,
        RoutedEventArgs e)
    {
        try
        {
            await EditProposalStore
                .ApplyAsync();

            Applied = true;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "Apply failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void Reject_Click(
        object sender,
        RoutedEventArgs e)
    {
        EditProposalStore.Clear();

        Applied = false;
        DialogResult = false;
        Close();
    }
}
