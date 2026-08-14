using QwenLocal.Skills;
using System.Windows;

namespace QwenLocal;

public partial class CommandReviewWindow : Window
{
    public bool Approved { get; private set; }

    public CommandReviewWindow(
        CommandApprovalRequest request)
    {
        InitializeComponent();

        WorkingDirectoryText.Text =
            request.WorkingDirectory;

        CommandText.Text =
            request.Command;
    }

    private void Run_Click(
        object sender,
        RoutedEventArgs e)
    {
        Approved = true;
        DialogResult = true;
        Close();
    }

    private void Reject_Click(
        object sender,
        RoutedEventArgs e)
    {
        Approved = false;
        DialogResult = false;
        Close();
    }
}
