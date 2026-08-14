namespace QwenLocal.Models;

public sealed record AgentActivityItem(
    string Title,
    string Detail,
    bool Success = true
);
