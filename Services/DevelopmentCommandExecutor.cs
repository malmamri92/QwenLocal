using System.IO;
using System.Diagnostics;
using System.Text;
using QwenLocal.Skills;

namespace QwenLocal.Services;

public static class DevelopmentCommandExecutor
{
    public static async Task<SkillResult> ExecuteAsync(
        string command,
        string workingDirectory,
        Func<CommandApprovalRequest, Task<bool>>? approveCommand,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command))
            return new SkillResult(false, "", "Command is empty.");

        if (!Directory.Exists(workingDirectory))
            return new SkillResult(false, "", "Working directory does not exist.");

        if (approveCommand is null)
            return new SkillResult(false, "", "Command approval service is unavailable.");

        var approved = await approveCommand(
            new CommandApprovalRequest(
                command,
                workingDirectory));

        if (!approved)
            return new SkillResult(false, "", "User rejected the command.");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/s");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(command);

            using var process = new Process
            {
                StartInfo = psi
            };

            if (!process.Start())
                return new SkillResult(false, "", "Failed to start command.");

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            using var timeoutCts =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);

            timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch
                {
                }

                return new SkillResult(
                    false,
                    "",
                    "Command timed out after 3 minutes.");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            var output = new StringBuilder();

            output.AppendLine($"COMMAND: {command}");
            output.AppendLine($"EXIT CODE: {process.ExitCode}");

            if (!string.IsNullOrWhiteSpace(stdout))
            {
                output.AppendLine();
                output.AppendLine("STDOUT:");
                output.AppendLine(Limit(stdout, 8000));
            }

            if (!string.IsNullOrWhiteSpace(stderr))
            {
                output.AppendLine();
                output.AppendLine("STDERR:");
                output.AppendLine(Limit(stderr, 4000));
            }

            return new SkillResult(
                process.ExitCode == 0,
                output.ToString(),
                process.ExitCode == 0
                    ? null
                    : $"Command exited with code {process.ExitCode}.");
        }
        catch (Exception ex)
        {
            return new SkillResult(false, "", ex.Message);
        }
    }

    private static string Limit(
        string text,
        int maxChars)
    {
        if (text.Length <= maxChars)
            return text;

        return text[..maxChars] +
            "\n...[output truncated]";
    }
}

