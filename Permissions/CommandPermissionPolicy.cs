namespace QwenLocal.Permissions;

public enum CommandPermissionMode
{
    AskEveryTime,
    AllowSafeCommands,
    FullAgent
}

public static class CommandPermissionPolicy
{
    public static bool CanAutoApprove(
        string command,
        CommandPermissionMode mode)
    {
        if (mode == CommandPermissionMode.FullAgent)
            return true;

        if (mode == CommandPermissionMode.AskEveryTime)
            return false;

        if (string.IsNullOrWhiteSpace(command))
            return false;

        var normalized = string.Join(
            " ",
            command
                .Trim()
                .Split(
                    (char[]?)null,
                    StringSplitOptions.RemoveEmptyEntries))
            .ToLowerInvariant();

        // لا نسمح بالتنفيذ التلقائي لأوامر مركبة أو redirect/pipes.
        if (normalized.Contains('&') ||
            normalized.Contains('|') ||
            normalized.Contains('>') ||
            normalized.Contains('<') ||
            normalized.Contains('^') ||
            normalized.Contains('\r') ||
            normalized.Contains('\n'))
        {
            return false;
        }

        var safeExact = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            "git status",
            "git status --short",
            "git status --porcelain",
            "git branch --show-current",
            "git --version",
            "dotnet --info",
            "dotnet --version",
            "python --version",
            "py --version"
        };

        if (safeExact.Contains(normalized))
            return true;

        var safePrefixes = new[]
        {
            "git diff",
            "git log",
            "git show",
            "git rev-parse",
            "git ls-files",

            "dotnet build",
            "dotnet test",

            "pytest",
            "python -m pytest",
            "py -m pytest"
        };

        return safePrefixes.Any(
            prefix =>
                normalized.Equals(
                    prefix,
                    StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(
                    prefix + " ",
                    StringComparison.OrdinalIgnoreCase));
    }
}
