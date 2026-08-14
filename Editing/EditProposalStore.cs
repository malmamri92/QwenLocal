using System.IO;
using System.Text;

namespace QwenLocal.Editing;

public sealed record PendingEditProposal(
    string ProjectPath,
    string RelativePath,
    string FullPath,
    string OriginalText,
    string UpdatedText,
    string OldText,
    string NewText
);

public static class EditProposalStore
{
    public static PendingEditProposal? Current { get; set; }

    public static void Clear()
    {
        Current = null;
    }

    public static async Task<string> ApplyAsync(
        CancellationToken cancellationToken = default)
    {
        var proposal = Current
            ?? throw new InvalidOperationException("No pending edit.");

        var backupRoot = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "QwenLocal",
            "Backups",
            DateTime.Now.ToString("yyyyMMdd-HHmmss"));

        var backupPath = Path.Combine(
            backupRoot,
            proposal.RelativePath);

        var backupDir = Path.GetDirectoryName(backupPath);

        if (!string.IsNullOrWhiteSpace(backupDir))
            Directory.CreateDirectory(backupDir);

        await File.WriteAllTextAsync(
            backupPath,
            proposal.OriginalText,
            Encoding.UTF8,
            cancellationToken);

        await File.WriteAllTextAsync(
            proposal.FullPath,
            proposal.UpdatedText,
            Encoding.UTF8,
            cancellationToken);

        Current = null;

        return backupPath;
    }
}

