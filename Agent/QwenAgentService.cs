using QwenLocal.Skills;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace QwenLocal.Agent;

public sealed class QwenAgentService
{
    private readonly HttpClient _http;
    private readonly SkillRegistry _skills;
    private readonly string _baseUrl;

    public QwenAgentService(
        HttpClient http,
        SkillRegistry skills,
        string baseUrl)
    {
        _http = http;
        _skills = skills;
        _baseUrl = baseUrl.TrimEnd('/');
    }

    public async Task<AgentResponse> RunAsync(
        string userPrompt,
        SkillContext context,
        CancellationToken cancellationToken = default)
    {
        var activities =
            new List<AgentToolActivity>();

        var executedCalls =
            new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

        var messages =
            new List<object>
            {
                new
                {
                    role = "system",
                    content =
                        "You are Qwen Local, a precise coding agent with real project tools. " +
                        "When the user asks to build the project, use build_project instead of inventing a shell command. " +
                        "When the user asks to run tests or verify changes, use run_tests instead of inventing a shell command. " +
                        "Use run_command only when no more specific tool fits. " +
                        "IMPORTANT: You CAN execute project commands through run_command. " +
                        "If the user explicitly asks you to run, execute, build, test, inspect with a command, or perform a Git command, you MUST use the appropriate tool instead of telling the user to run it manually. " +
                        "Never say you cannot execute terminal commands when run_command is available. " +
                        "You have a limited context window, so keep tool usage focused. " +
                        "Use search_project first when you do not know the exact file. " +
                        "Use read_file only on the relevant file and only the line range you need. " +
                        "Never dump entire large files. " +
                        "Never claim to have read a file unless a tool supplied its content. " +
                        "When enough evidence is available, stop calling tools and answer the user. " +
                        "The edit_file tool only CREATES A PROPOSAL. It never means the edit was applied. " +
                        "After creating an edit proposal, tell the user it is awaiting review."
                },
                new
                {
                    role = "user",
                    content = userPrompt
                }
            };

        var tools = BuildTools();

        const int maxAgentRounds = 8;
        var remainingToolBudgetChars = 12000;

        for (var round = 0;
             round < maxAgentRounds;
             round++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var forceFinalAnswer =
                round >= maxAgentRounds - 2 ||
                remainingToolBudgetChars <= 2000;

            var body = new
            {
                model = "qwen3-coder",
                messages,
                tools,
                tool_choice =
                    forceFinalAnswer
                        ? "none"
                        : "auto",
                temperature = 0.2,
                max_tokens = 2048,
                stream = false
            };

            var json =
                JsonSerializer.Serialize(body);

            using var request =
                new HttpRequestMessage(
                    HttpMethod.Post,
                    $"{_baseUrl}/v1/chat/completions");

            request.Content =
                new StringContent(
                    json,
                    Encoding.UTF8,
                    "application/json");

            using var response =
                await _http.SendAsync(
                    request,
                    cancellationToken);

            var responseText =
                await response.Content.ReadAsStringAsync(
                    cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new Exception(
                    $"llama-server HTTP {(int)response.StatusCode}: {responseText}");
            }

            using var document =
                JsonDocument.Parse(responseText);

            var choice =
                document.RootElement
                    .GetProperty("choices")[0];

            var message =
                choice.GetProperty("message");

            var assistantContent =
                message.TryGetProperty(
                    "content",
                    out var contentElement) &&
                contentElement.ValueKind ==
                    JsonValueKind.String
                    ? contentElement.GetString()
                    : null;

            var calls =
                ParseToolCalls(
                    message,
                    assistantContent);

            if (calls.Count == 0)
            {
                // Never leak raw tool protocol to the UI.
                if (ContainsRawToolMarkup(
                        assistantContent))
                {
                    return new AgentResponse(
                        "The model produced a malformed tool call that could not be executed.",
                        round + 1,
                        false,
                        activities);
                }

                return new AgentResponse(
                    assistantContent ?? "",
                    round + 1,
                    false,
                    activities);
            }

            // Add a normalized assistant tool-call message back to history.
            var normalizedToolCalls =
                calls.Select(
                    call => new
                    {
                        id = call.Id,
                        type = "function",
                        function = new
                        {
                            name = call.Name,
                            arguments =
                                call.ArgumentsJson
                        }
                    })
                .ToArray();

            messages.Add(new
            {
                role = "assistant",
                content = (string?)null,
                tool_calls = normalizedToolCalls
            });

            foreach (var call in calls)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var signature =
                    call.Name + ":" +
                    call.ArgumentsJson;

                if (!executedCalls.Add(signature))
                {
                    messages.Add(new
                    {
                        role = "tool",
                        tool_call_id = call.Id,
                        content =
                            "This exact tool call was already executed. " +
                            "Do not repeat it. Use the evidence already collected or choose a different focused action."
                    });

                    continue;
                }

                JsonElement arguments;

                try
                {
                    using var argsDoc =
                        JsonDocument.Parse(
                            string.IsNullOrWhiteSpace(
                                call.ArgumentsJson)
                                ? "{}"
                                : call.ArgumentsJson);

                    arguments =
                        argsDoc.RootElement.Clone();
                }
                catch
                {
                    using var empty =
                        JsonDocument.Parse("{}");

                    arguments =
                        empty.RootElement.Clone();
                }

                var result =
                    await _skills.ExecuteAsync(
                        call.Name,
                        arguments,
                        context,
                        cancellationToken);

                var fullToolOutput =
                    result.Success
                        ? result.Output
                        : $"SKILL ERROR: {result.Error}";

                activities.Add(
                    new AgentToolActivity(
                        call.Name,
                        call.ArgumentsJson,
                        result.Success,
                        LimitText(
                            fullToolOutput,
                            1200)));

                string toolOutput;

                if (remainingToolBudgetChars <= 0)
                {
                    toolOutput =
                        "Tool context budget exhausted. " +
                        "Do not call more tools. Answer using the evidence already collected.";
                }
                else
                {
                    var maxForThisTool =
                        Math.Min(
                            5000,
                            remainingToolBudgetChars);

                    toolOutput =
                        LimitText(
                            fullToolOutput,
                            maxForThisTool);

                    remainingToolBudgetChars -=
                        toolOutput.Length;
                }

                messages.Add(new
                {
                    role = "tool",
                    tool_call_id = call.Id,
                    content = toolOutput
                });
            }
        }

        return new AgentResponse(
            "Agent stopped because the maximum tool-call rounds were reached.",
            maxAgentRounds,
            true,
            activities);
    }

    private static List<ParsedToolCall>
        ParseToolCalls(
            JsonElement message,
            string? assistantContent)
    {
        var calls =
            new List<ParsedToolCall>();

        // First choice: OpenAI-compatible structured tool_calls.
        if (message.TryGetProperty(
                "tool_calls",
                out var structured) &&
            structured.ValueKind ==
                JsonValueKind.Array)
        {
            foreach (var toolCall in
                structured.EnumerateArray())
            {
                if (!toolCall.TryGetProperty(
                        "function",
                        out var function))
                {
                    continue;
                }

                if (!function.TryGetProperty(
                        "name",
                        out var nameElement))
                {
                    continue;
                }

                var name =
                    nameElement.GetString();

                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var id =
                    toolCall.TryGetProperty(
                        "id",
                        out var idElement)
                        ? idElement.GetString()
                        : null;

                id ??=
                    "call_" +
                    Guid.NewGuid()
                        .ToString("N");

                var argumentsJson = "{}";

                if (function.TryGetProperty(
                        "arguments",
                        out var args))
                {
                    if (args.ValueKind ==
                        JsonValueKind.String)
                    {
                        argumentsJson =
                            args.GetString() ?? "{}";
                    }
                    else if (args.ValueKind ==
                             JsonValueKind.Object)
                    {
                        argumentsJson =
                            args.GetRawText();
                    }
                }

                calls.Add(
                    new ParsedToolCall(
                        id,
                        name,
                        argumentsJson));
            }

            if (calls.Count > 0)
                return calls;
        }

        // Fallback: Qwen3-Coder XML-like raw tool syntax.
        if (string.IsNullOrWhiteSpace(
                assistantContent))
        {
            return calls;
        }

        var blocks =
            Regex.Matches(
                assistantContent,
                @"<tool_call>(.*?)</tool_call>",
                RegexOptions.Singleline |
                RegexOptions.IgnoreCase);

        foreach (Match block in blocks)
        {
            var body = block.Groups[1].Value;

            var functionMatch =
                Regex.Match(
                    body,
                    @"<function=([^>]+)>",
                    RegexOptions.IgnoreCase);

            if (!functionMatch.Success)
                continue;

            var functionName =
                functionMatch
                    .Groups[1]
                    .Value
                    .Trim();

            if (string.IsNullOrWhiteSpace(
                    functionName))
            {
                continue;
            }

            var parameters =
                new Dictionary<string, object?>(
                    StringComparer.OrdinalIgnoreCase);

            var parameterMatches =
                Regex.Matches(
                    body,
                    @"<parameter=([^>]+)>(.*?)</parameter>",
                    RegexOptions.Singleline |
                    RegexOptions.IgnoreCase);

            foreach (Match parameter in
                parameterMatches)
            {
                var parameterName =
                    parameter
                        .Groups[1]
                        .Value
                        .Trim();

                var parameterValue =
                    parameter
                        .Groups[2]
                        .Value
                        .Trim();

                if (string.IsNullOrWhiteSpace(
                        parameterName))
                {
                    continue;
                }

                // Preserve integer parameters as numbers where possible.
                if (int.TryParse(
                        parameterValue,
                        out var integerValue))
                {
                    parameters[parameterName] =
                        integerValue;
                }
                else
                {
                    parameters[parameterName] =
                        parameterValue;
                }
            }

            var argumentsJson =
                JsonSerializer.Serialize(
                    parameters);

            calls.Add(
                new ParsedToolCall(
                    "call_" +
                    Guid.NewGuid()
                        .ToString("N"),
                    functionName,
                    argumentsJson));
        }

        return calls;
    }

    private static bool ContainsRawToolMarkup(
        string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return false;

        return
            content.Contains(
                "<tool_call>",
                StringComparison.OrdinalIgnoreCase) ||
            content.Contains(
                "<function=",
                StringComparison.OrdinalIgnoreCase);
    }

    private static string LimitText(
        string? text,
        int maxChars)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        if (text.Length <= maxChars)
            return text;

        return text[..maxChars] +
            "\n...[truncated to protect the model context window]";
    }

    private object[] BuildTools()
    {
        return _skills.Skills
            .Select(skill => new
            {
                type = "function",
                function = new
                {
                    name =
                        skill.Definition.Name,

                    description =
                        skill.Definition.Description,

                    parameters = new
                    {
                        type = "object",

                        properties =
                            skill.Definition.Parameters
                                .ToDictionary(
                                    p => p.Name,
                                    p => (object)new
                                    {
                                        type = p.Type,
                                        description =
                                            p.Description
                                    }),

                        required =
                            skill.Definition.Parameters
                                .Where(p => p.Required)
                                .Select(p => p.Name)
                                .ToArray(),

                        additionalProperties = false
                    }
                }
            })
            .Cast<object>()
            .ToArray();
    }

    private sealed record ParsedToolCall(
        string Id,
        string Name,
        string ArgumentsJson);
}

public sealed record AgentToolActivity(
    string SkillName,
    string Arguments,
    bool Success,
    string Result
);

public sealed record AgentResponse(
    string Content,
    int Rounds,
    bool HitRoundLimit,
    IReadOnlyList<AgentToolActivity> Activities
);
