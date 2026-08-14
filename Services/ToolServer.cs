using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using QwenLocal.Skills;

namespace QwenLocal.Services;

/// <summary>
/// Local loopback HTTP server that exposes the existing <see cref="SkillRegistry"/>
/// to the Python AgentBackend process. This is the only bridge between
/// Qwen-Agent's tool calls and the real, already-approved-and-tested C#
/// skills (including the edit/command approval dialogs) - no skill logic is
/// duplicated in Python.
/// </summary>
public sealed class ToolServer : IDisposable
{
    private const int PerCallOutputCharLimit = 5000;

    private readonly SkillRegistry _skills;
    private readonly Func<SkillContext> _contextProvider;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public int Port { get; private set; }

    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public ToolServer(
        SkillRegistry skills,
        Func<SkillContext> contextProvider)
    {
        _skills = skills;
        _contextProvider = contextProvider;
    }

    public void Start(int preferredPort)
    {
        Port = RuntimeConfig.FindFreePort(preferredPort);

        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => ListenLoopAsync(_cts.Token));

        AppLog.Info($"ToolServer started on {BaseUrl}");
    }

    private async Task ListenLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested &&
               _listener is { IsListening: true })
        {
            HttpListenerContext context;

            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error("ToolServer accept loop error", ex);
                continue;
            }

            _ = Task.Run(
                () => HandleRequestAsync(context, cancellationToken),
                cancellationToken);
        }
    }

    private async Task HandleRequestAsync(
        HttpListenerContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath ?? "";

            if (context.Request.HttpMethod == "GET" && path == "/health")
            {
                await WriteJsonAsync(
                    context.Response,
                    200,
                    """{"status":"ok"}""");
                return;
            }

            if (context.Request.HttpMethod == "POST" &&
                path.StartsWith("/tools/", StringComparison.Ordinal))
            {
                var skillName = path["/tools/".Length..].Trim('/');
                await HandleToolCallAsync(context, skillName, cancellationToken);
                return;
            }

            await WriteJsonAsync(
                context.Response,
                404,
                """{"success":false,"error":"Not found"}""");
        }
        catch (Exception ex)
        {
            AppLog.Error("ToolServer request handling failed", ex);

            try
            {
                await WriteJsonAsync(
                    context.Response,
                    500,
                    JsonSerializer.Serialize(new { success = false, error = ex.Message }));
            }
            catch
            {
            }
        }
    }

    private async Task HandleToolCallAsync(
        HttpListenerContext context,
        string skillName,
        CancellationToken cancellationToken)
    {
        string body;

        using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync(cancellationToken);
        }

        JsonElement arguments;

        try
        {
            using var doc = JsonDocument.Parse(
                string.IsNullOrWhiteSpace(body) ? "{}" : body);

            arguments = doc.RootElement.Clone();
        }
        catch
        {
            using var empty = JsonDocument.Parse("{}");
            arguments = empty.RootElement.Clone();
        }

        var result = await _skills.ExecuteAsync(
            skillName,
            arguments,
            _contextProvider(),
            cancellationToken);

        var limitedOutput = TextLimiter.Limit(result.Output, PerCallOutputCharLimit);

        var responseJson = JsonSerializer.Serialize(new
        {
            success = result.Success,
            output = limitedOutput,
            error = result.Error
        });

        await WriteJsonAsync(context.Response, 200, responseJson);
    }

    private static async Task WriteJsonAsync(
        HttpListenerResponse response,
        int statusCode,
        string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);

        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;

        await response.OutputStream.WriteAsync(bytes);
        response.OutputStream.Close();
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
            _listener?.Stop();
            _listener?.Close();
        }
        catch (Exception ex)
        {
            AppLog.Error("ToolServer stop failed", ex);
        }
    }

    public void Dispose() => Stop();
}
