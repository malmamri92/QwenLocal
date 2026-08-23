using System.Text.Json;
using System.IO;
using System.Linq;

namespace QwenLocal.Services;

public sealed class ModelSettings
{
    public string ProfileName { get; set; } = "الافتراضي";
    public string ConnectionMode { get; set; } = "llama.cpp";
    public string? ServerExecutable { get; set; }
    public string? ModelFile { get; set; }
    public string EndpointUrl { get; set; } = "http://127.0.0.1:11434/v1";
    public string ModelName { get; set; } = "";
    public int ContextSize { get; set; } = 16384;
    public int GpuLayers { get; set; } = -1;
    public bool FlashAttention { get; set; } = true;
}

public sealed class ModelProfile
{
    public string Name { get; set; } = "الافتراضي";
    public ModelSettings Settings { get; set; } = new();
}

public static class ModelSettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QwenLocal", "settings.json");

    public static string ProfilesFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QwenLocal", "profiles.json");

    public static IReadOnlyList<ModelProfile> LoadProfiles()
    {
        try
        {
            if (File.Exists(ProfilesFilePath))
                return JsonSerializer.Deserialize<List<ModelProfile>>(File.ReadAllText(ProfilesFilePath)) ?? new();
        }
        catch { }
        return new[] { new ModelProfile() };
    }

    public static void SaveProfile(ModelProfile profile)
    {
        var profiles = LoadProfiles().Where(p => !p.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        profiles.Add(profile);
        Directory.CreateDirectory(Path.GetDirectoryName(ProfilesFilePath)!);
        File.WriteAllText(ProfilesFilePath, JsonSerializer.Serialize(profiles, Options));
    }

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

    public static IReadOnlyList<string> FindLocalModels()
    {
        var folders = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Path.Combine(AppContext.BaseDirectory, "Models")
        };

        return folders.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.gguf", SearchOption.TopDirectoryOnly))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path)
            .Select(path => $"{FormatSize(new FileInfo(path).Length)}  —  {path}")
            .ToList();
    }

    private static string FormatSize(long bytes)
    {
        var size = bytes;
        var units = new[] { "B", "KB", "MB", "GB", "TB" };
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.##} {units[unit]}";
    }
}
