using System.Text.Json;
using System.IO;
using System.Linq;

namespace QwenLocal.Services;

public sealed class ModelSettings
{
    public string ConnectionMode { get; set; } = "llama.cpp";
    public string? ServerExecutable { get; set; }
    public string? ModelFile { get; set; }
    public string EndpointUrl { get; set; } = "http://127.0.0.1:11434/v1";
    public string ModelName { get; set; } = "";
}

public static class ModelSettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QwenLocal", "settings.json");

    public static string NormalizeEndpoint(string value)
    {
        var endpoint = value.Trim().TrimEnd('/');
        if (endpoint.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            return endpoint;
        return endpoint + "/v1";
    }

    public static bool IsLocalEndpoint(string value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               uri.Scheme == Uri.UriSchemeHttp &&
               (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.Equals("::1", StringComparison.OrdinalIgnoreCase));
    }

    public static ModelSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<ModelSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }

        return new();
    }

    public static void Save(ModelSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
    }

    public static string? DiscoverServer()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "llama-server.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "llama.cpp", "llama-server.exe")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public static string? DiscoverModel()
    {
        var folders = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Path.Combine(AppContext.BaseDirectory, "Models")
        };

        return folders.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.gguf", SearchOption.TopDirectoryOnly))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }
}
