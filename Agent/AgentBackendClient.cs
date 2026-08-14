using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using QwenLocal.Services;

namespace QwenLocal.Agent;

/// <summary>
/// Thin HTTP client for the local AgentBackend process (FastAPI + Qwen-Agent).
/// All planning, tool selection, and looping happens in Python now - this
/// class only sends the user's prompt and turns the JSON response into the
/// same shape the WPF UI already knows how to display.
/// </summary>
public sealed class AgentBackendClient
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;

    public AgentBackendClient(HttpClient http, string baseUrl)
    {
        _http = http;
        _baseUrl = baseUrl.TrimEnd('/');
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(2));

            using var response = await _http.GetAsync($"{_baseUrl}/health", cts.Token);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<AgentResponse> RunAsync(
        string userPrompt,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/chat")
            {
                Content = JsonContent.Create(new ChatRequestDto(userPrompt))
            };

            using var response = await _http.SendAsync(request, cancellationToken);
            var responseText = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                AppLog.Error($"AgentBackend HTTP {(int)response.StatusCode}: {responseText}");

                return new AgentResponse(
                    "The local agent backend returned an error. Check AgentBackend/logs/backend.log.",
                    0,
                    false,
                    Array.Empty<AgentToolActivity>());
            }

            var dto = JsonSerializer.Deserialize<ChatResponseDto>(
                responseText,
                JsonOptions);

            if (dto is null)
            {
                return new AgentResponse(
                    "The agent backend returned an unreadable response.",
                    0,
                    false,
                    Array.Empty<AgentToolActivity>());
            }

            var activities = dto.Activities
                .Select(a => new AgentToolActivity(a.Skill, a.Arguments, a.Success, a.Result))
                .ToList();

            return new AgentResponse(
                dto.Content,
                activities.Count,
                dto.HitRoundLimit,
                activities);
        }
        catch (Exception ex)
        {
            AppLog.Error("AgentBackend request failed", ex);

            return new AgentResponse(
                "Could not reach the local agent backend. It may still be starting up.",
                0,
                false,
                Array.Empty<AgentToolActivity>());
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed record ChatRequestDto(
        [property: JsonPropertyName("prompt")] string Prompt);

    private sealed record ChatResponseDto(
        [property: JsonPropertyName("content")] string Content,
        [property: JsonPropertyName("activities")] List<ToolActivityDto> Activities,
        [property: JsonPropertyName("hit_round_limit")] bool HitRoundLimit);

    private sealed record ToolActivityDto(
        [property: JsonPropertyName("skill")] string Skill,
        [property: JsonPropertyName("arguments")] string Arguments,
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("result")] string Result);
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
