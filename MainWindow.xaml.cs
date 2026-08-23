using QwenLocal.Models;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using QwenLocal.Services;

namespace QwenLocal;

public sealed class FileTreeNode
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required bool IsDirectory { get; init; }

    public string Icon => IsDirectory ? "▸" : "•";

    public Brush IconBrush =>
        new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(
                IsDirectory ? "#22C55E" : "#718096"));

    public ObservableCollection<FileTreeNode> Children { get; } = new();
}

public partial class MainWindow : Window
{
    private static readonly HttpClient Http = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private Process? _serverProcess;
    private Process? _backendProcess;
    private QwenLocal.Services.ToolServer? _toolServer;
    private Agent.AgentBackendClient? _agentBackendClient;
    private CancellationTokenSource? _generationCts;
    private FileSystemWatcher? _projectWatcher;
    private CancellationTokenSource? _refreshCts;

    private bool _serverReady;
    private string? _projectPath;

    private const int PreferredLlamaPort = 8080;
    private const int PreferredToolServerPort = 8099;
    private const int PreferredBackendPort = 8091;

    private string BaseUrl { get; set; } = $"http://127.0.0.1:{PreferredLlamaPort}";
    private string ApiBaseUrl => BaseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
        ? BaseUrl
        : $"{BaseUrl}/v1";
    private ModelSettings Settings { get; set; } = ModelSettingsStore.Load();

    private static readonly HashSet<string> IgnoredFolders =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".git",
            ".vs",
            ".idea",
            "bin",
            "obj",
            "node_modules",
            "__pycache__",
            ".vscode",
            "coverage",
            "dist",
            "build",
            ".cache",
            ".mypy_cache",
            ".ruff_cache",
            ".pytest_cache"
        };

    public MainWindow()
    {
        InitializeComponent();
        UpdatePermissionModeUi();
        AgentActivityList.ItemsSource = _agentActivity;

        Loaded += async (_, _) =>
        {
            InputBox.Focus();
            if (Settings.ConnectionMode == "llama.cpp" &&
                (!File.Exists(Settings.ServerExecutable) || !File.Exists(Settings.ModelFile)))
            {
                var setup = new ModelSetupWindow(Settings) { Owner = this };
                if (setup.ShowDialog() != true)
                {
                    SetStatus("غير مُعد", "#EF4444");
                    ChatOutput.Text = "اختر مشغل النموذج وملف GGUF من إعداد الاتصال للبدء.";
                    return;
                }
                Settings = setup.Settings;
            }
            await StartServerAsync();
        };
    }

    private async Task StartServerAsync()
    {
        SetStatus("جاري تشغيل Qwen...", "#F59E0B");

        try
        {
            await StartLlamaServerAsync();

            _serverReady = true;
            SetStatus("متصل", "#22C55E");
        }
        catch (Exception ex)
        {
            _serverReady = false;
            SetStatus("غير متصل", "#EF4444");
            ChatOutput.Text =
                $"تعذر تشغيل Qwen:\n{ex.Message}";
            Services.AppLog.Error("Startup sequence failed", ex);
        }
    }

    private async Task StartLlamaServerAsync()
    {
        if (Settings.ConnectionMode != "llama.cpp")
        {
            BaseUrl = Settings.EndpointUrl.TrimEnd('/');
            if (!ModelSettingsStore.IsLocalEndpoint(BaseUrl))
                throw new InvalidOperationException("عنوان الخادم يجب أن يكون محليًا على جهاز العميل.");
            if (!await IsUrlHealthyAsync($"{BaseUrl}/models"))
                throw new InvalidOperationException(
                    $"تعذر الاتصال بالخادم المحلي: {BaseUrl}");
            return;
        }

        BaseUrl = $"http://127.0.0.1:{PreferredLlamaPort}";

        if (await IsUrlHealthyAsync($"{BaseUrl}/health"))
        {
            // Already running (started outside the app, or a previous
            // instance we don't own) - reuse it rather than starting a
            // second copy on a different port.
            return;
        }

        var serverExe = Settings.ServerExecutable!;
        var model = Settings.ModelFile!;

        if (!File.Exists(serverExe))
            throw new FileNotFoundException(
                "لم يتم العثور على llama-server.exe في المسار المحفوظ.",
                serverExe);

        if (!File.Exists(model))
            throw new FileNotFoundException("لم يتم العثور على ملف النموذج في المسار المحفوظ.", model);

        var port =
            Services.RuntimeConfig.IsPortFree(PreferredLlamaPort)
                ? PreferredLlamaPort
                : Services.RuntimeConfig.FindFreePort(PreferredLlamaPort + 1);

        BaseUrl = $"http://127.0.0.1:{port}";

        var args =
            $"-m \"{model}\" " +
            $"--gpu-layers {(Settings.GpuLayers < 0 ? "all" : Settings.GpuLayers.ToString())} " +
            $"--ctx-size {Settings.ContextSize} " +
            "--cache-type-k q8_0 " +
            "--cache-type-v q8_0 " +
            $"--flash-attn {(Settings.FlashAttention ? "on" : "off")} " +
            "--fit off " +
            "--jinja " +
            "--host 127.0.0.1 " +
            $"--port {port}";

        var psi = new ProcessStartInfo
        {
            FileName = serverExe,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        _serverProcess = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true
        };

        var llamaLog = CreateProcessLogWriter("llama-server.log");
        _serverProcess.OutputDataReceived += (_, e) => llamaLog(e.Data);
        _serverProcess.ErrorDataReceived += (_, e) => llamaLog(e.Data);

        _serverProcess.Start();
        _serverProcess.BeginOutputReadLine();
        _serverProcess.BeginErrorReadLine();

        for (var i = 0; i < 180; i++)
        {
            if (_serverProcess.HasExited)
                throw new Exception(
                    "llama-server توقف أثناء تحميل النموذج.");

            if (await IsUrlHealthyAsync($"{BaseUrl}/health"))
                return;

            await Task.Delay(1000);
        }

        throw new TimeoutException(
            "استغرق تحميل Qwen وقتًا أطول من المتوقع.");
    }

    private void StartToolServer()
    {
        _toolServer = new Services.ToolServer(
            _skillRegistry,
            () => CurrentSkillContext);

        _toolServer.Start(PreferredToolServerPort);
    }

    private async Task EnsureAgentRuntimeAsync()
    {
        if (_agentBackendClient is not null &&
            await _agentBackendClient.IsHealthyAsync())
            return;

        SetStatus("جاري تشغيل أدوات المشروع...", "#F59E0B");
        _toolServer ??= new Services.ToolServer(
            _skillRegistry,
            () => CurrentSkillContext);

        if (_toolServer.Port == 0)
            _toolServer.Start(PreferredToolServerPort);

        await StartAgentBackendAsync();
        SetStatus("متصل", "#22C55E");
    }

    private async Task StartAgentBackendAsync()
    {
        var backendDir = Services.RuntimeConfig.FindAgentBackendDirectory();

        if (backendDir is null)
            throw new DirectoryNotFoundException(
                "لم يتم العثور على مجلد AgentBackend (server.py).");

        var pythonExe = Path.Combine(backendDir, ".venv", "Scripts", "python.exe");

        if (!File.Exists(pythonExe))
            throw new FileNotFoundException(
                "لم يتم العثور على بيئة Python (.venv) الخاصة بـ AgentBackend.",
                pythonExe);

        var backendUrl = $"http://127.0.0.1:{PreferredBackendPort}";

        if (await IsUrlHealthyAsync($"{backendUrl}/health"))
        {
            _agentBackendClient = new Agent.AgentBackendClient(Http, backendUrl);
            return;
        }

        var port =
            Services.RuntimeConfig.IsPortFree(PreferredBackendPort)
                ? PreferredBackendPort
                : Services.RuntimeConfig.FindFreePort(PreferredBackendPort + 1);

        backendUrl = $"http://127.0.0.1:{port}";

        var args =
            $"server.py " +
            $"--port {port} " +
            $"--llama-url \"{ApiBaseUrl}\" " +
            $"--tools-url \"{_toolServer!.BaseUrl}\"";

        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            Arguments = args,
            WorkingDirectory = backendDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        _backendProcess = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true
        };

        var backendLog = CreateProcessLogWriter("backend-stdout.log");
        _backendProcess.OutputDataReceived += (_, e) => backendLog(e.Data);
        _backendProcess.ErrorDataReceived += (_, e) => backendLog(e.Data);

        _backendProcess.Start();
        _backendProcess.BeginOutputReadLine();
        _backendProcess.BeginErrorReadLine();

        _agentBackendClient = new Agent.AgentBackendClient(Http, backendUrl);

        for (var i = 0; i < 60; i++)
        {
            if (_backendProcess.HasExited)
                throw new Exception(
                    "توقفت عملية AgentBackend أثناء بدء التشغيل. راجع AgentBackend/logs/backend.log.");

            if (await _agentBackendClient.IsHealthyAsync())
                return;

            await Task.Delay(1000);
        }

        throw new TimeoutException(
            "استغرق تشغيل Qwen-Agent Backend وقتًا أطول من المتوقع.");
    }

    private static Action<string?> CreateProcessLogWriter(string fileName)
    {
        var logDir = Path.Combine(AppContext.BaseDirectory, "Logs");

        return line =>
        {
            if (string.IsNullOrEmpty(line))
                return;

            try
            {
                Directory.CreateDirectory(logDir);

                var timestamp = DateTime.Now.ToString(
                    "yyyy-MM-dd HH:mm:ss",
                    System.Globalization.CultureInfo.InvariantCulture);

                File.AppendAllText(
                    Path.Combine(logDir, fileName),
                    $"{timestamp} {line}{Environment.NewLine}");
            }
            catch
            {
            }
        };
    }

    private static async Task<bool> IsUrlHealthyAsync(string healthUrl)
    {
        try
        {
            using var cts =
                new CancellationTokenSource(
                    TimeSpan.FromSeconds(1));

            using var response =
                await Http.GetAsync(
                    healthUrl,
                    cts.Token);

            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private void OpenFolderButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select project folder",
            Multiselect = false
        };

        if (dialog.ShowDialog() != true)
            return;

        LoadProject(dialog.FolderName);
    }

    private void LoadProject(string path)
    {
        _projectPath = path;

        ProjectNameText.Text =
            new DirectoryInfo(path).Name;

        ProjectPathText.Text = path;
        CloseFolderButton.IsEnabled = true;

        RefreshProjectTree();
        StartProjectWatcher(path);
        _ = StartIndexingAsync(path);
    }

    private void CloseFolderButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        CloseCurrentProject();
    }

    private async void ModelSetupButton_Click(object sender, RoutedEventArgs e)
    {
        var setup = new ModelSetupWindow(Settings) { Owner = this };
        if (setup.ShowDialog() == true)
        {
            Settings = setup.Settings;

            if (_serverProcess is not null && !_serverProcess.HasExited)
            {
                SetStatus("جاري تطبيق النموذج الجديد...", "#F59E0B");
                await RestartOwnedAgentRuntimeAsync();
                if (_serverReady)
                    SetStatus("متصل", "#22C55E");
                else
                    SetStatus("غير متصل", "#EF4444");
            }
            else
            {
                MessageBox.Show(
                    this,
                    "تم حفظ الإعدادات. ستُستخدم عند بدء التشغيل.",
                    "تم الحفظ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
    }

    private void CloseCurrentProject()
    {
        // Stop watching the old project.
        if (_projectWatcher is not null)
        {
            try
            {
                _projectWatcher.EnableRaisingEvents = false;
                _projectWatcher.Dispose();
            }
            catch
            {
            }

            _projectWatcher = null;
        }

        // Cancel delayed tree refresh work.
        if (_refreshCts is not null)
        {
            try
            {
                _refreshCts.Cancel();
                _refreshCts.Dispose();
            }
            catch
            {
            }

            _refreshCts = null;
        }

        // Cancel indexing of the old project.
        if (_indexingCts is not null)
        {
            try
            {
                _indexingCts.Cancel();
                _indexingCts.Dispose();
            }
            catch
            {
            }

            _indexingCts = null;
        }

        // Forget the old project's index in this UI session.
        _projectIndex = null;
        _indexedFileCount = 0;

        // Clear any pending edit proposal belonging to the old project.
        QwenLocal.Editing.EditProposalStore.Current = null;

        // Disconnect the project from all skills.
        _projectPath = null;

        // Reset project UI.
        FilesTree.ItemsSource = null;

        ProjectNameText.Text = "No project";
        ProjectPathText.Text = "Open a folder to begin";
        ProjectStatsText.Text = "0 files";

        CloseFolderButton.IsEnabled = false;

        // This deliberately does NOT stop llama-server or AgentBackend.
        // The model stays loaded and ready for the next folder.
    }
    private void RefreshProjectTree()
    {
        if (_projectPath is null ||
            !Directory.Exists(_projectPath))
            return;

        try
        {
            var roots = BuildDirectoryChildren(
                _projectPath);

            var fileCounts = CountProjectFiles(_projectPath);

            Dispatcher.Invoke(() =>
            {
                FilesTree.ItemsSource = roots;
                ProjectStatsText.Text = $"{fileCounts.visible:N0} files · {fileCounts.indexable:N0} indexable";
            });
        }
        catch
        {
        }
    }

    private ObservableCollection<FileTreeNode>
        BuildDirectoryChildren(string directory)
    {
        var result =
            new ObservableCollection<FileTreeNode>();

        try
        {
            foreach (var dir in
                Directory.EnumerateDirectories(directory)
                    .OrderBy(x => Path.GetFileName(x)))
            {
                var name = Path.GetFileName(dir);

                if (IgnoredFolders.Contains(name) ||
    name.StartsWith("build_", StringComparison.OrdinalIgnoreCase))
    continue;

                var node = new FileTreeNode
                {
                    Name = name,
                    FullPath = dir,
                    IsDirectory = true
                };

                foreach (var child in
                    BuildDirectoryChildren(dir))
                {
                    node.Children.Add(child);
                }

                result.Add(node);
            }

            foreach (var file in
    Directory.EnumerateFiles(directory)
        .Where(file =>
        {
            var ext = Path.GetExtension(file);

            return ext is not ".exe"
                and not ".dll"
                and not ".pyc"
                and not ".pdb"
                and not ".obj"
                and not ".bin";
        })
        .OrderBy(x => Path.GetFileName(x)))
{
                result.Add(
                    new FileTreeNode
                    {
                        Name = Path.GetFileName(file),
                        FullPath = file,
                        IsDirectory = false
                    });
            }
        }
        catch
        {
        }

        return result;
    }

    private static readonly HashSet<string> IndexableExtensions =
    new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".py", ".js", ".ts", ".tsx", ".jsx",
        ".html", ".css", ".scss",
        ".json", ".xml", ".yaml", ".yml",
        ".md", ".txt", ".log",
        ".ps1", ".bat", ".cmd",
        ".cpp", ".c", ".h", ".hpp",
        ".java", ".kt", ".rs", ".go",
        ".ini", ".toml", ".cfg",
        ".iss", ".spec", ".csproj", ".sln"
    };

private (int visible, int indexable) CountProjectFiles(string root)
{
    int visible = 0;
    int indexable = 0;

    var stack = new Stack<string>();
    stack.Push(root);

    while (stack.Count > 0)
    {
        var current = stack.Pop();

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(current))
            {
                var name = Path.GetFileName(dir);

                if (IgnoredFolders.Contains(name) ||
                    name.StartsWith("build_", StringComparison.OrdinalIgnoreCase))
                    continue;

                stack.Push(dir);
            }

            foreach (var file in Directory.EnumerateFiles(current))
            {
                var ext = Path.GetExtension(file);

                if (ext is ".exe"
                    or ".dll"
                    or ".pyc"
                    or ".pdb"
                    or ".obj"
                    or ".bin")
                    continue;

                visible++;

                if (IndexableExtensions.Contains(ext))
                    indexable++;
            }
        }
        catch
        {
        }
    }

    return (visible, indexable);
}

    private void StartProjectWatcher(
        string path)
    {
        _projectWatcher?.Dispose();

        _projectWatcher =
            new FileSystemWatcher(path)
            {
                IncludeSubdirectories = true,
                EnableRaisingEvents = true,
                NotifyFilter =
                    NotifyFilters.FileName |
                    NotifyFilters.DirectoryName |
                    NotifyFilters.LastWrite
            };

        _projectWatcher.Created += ProjectChanged;
        _projectWatcher.Deleted += ProjectChanged;
        _projectWatcher.Changed += ProjectChanged;
        _projectWatcher.Renamed += ProjectChanged;
    }

    private async void ProjectChanged(
        object sender,
        FileSystemEventArgs e)
    {
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();

        _refreshCts =
            new CancellationTokenSource();

        try
        {
            await Task.Delay(
                350,
                _refreshCts.Token);

            RefreshProjectTree();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SetStatus(
        string text,
        string color)
    {
        Dispatcher.Invoke(() =>
        {
            StatusText.Text = text;

            StatusDot.Fill =
                (SolidColorBrush)
                new BrushConverter()
                .ConvertFromString(color)!;
        });
    }

    private async Task RestartOwnedAgentRuntimeAsync()
    {
        try
        {
            _serverReady = false;

            if (_backendProcess is not null)
            {
                try
                {
                    if (!_backendProcess.HasExited)
                    {
                        _backendProcess.Kill(
                            entireProcessTree: true);

                        await _backendProcess.WaitForExitAsync();
                    }
                }
                catch
                {
                }

                _backendProcess.Dispose();
                _backendProcess = null;
            }

            _agentBackendClient = null;

            if (_serverProcess is not null)
            {
                try
                {
                    if (!_serverProcess.HasExited)
                    {
                        _serverProcess.Kill(
                            entireProcessTree: true);

                        await _serverProcess.WaitForExitAsync();
                    }
                }
                catch
                {
                }

                _serverProcess.Dispose();
                _serverProcess = null;
            }

            await Task.Delay(500);

            await StartLlamaServerAsync();
            if (_toolServer is not null || _agentBackendClient is not null)
            {
                _toolServer?.Stop();
                _toolServer = null;
                StartToolServer();
                await StartAgentBackendAsync();
            }

            _serverReady = true;
        }
        catch (Exception ex)
        {
            Services.AppLog.Error(
                "Failed to restart local agent runtime after cancellation",
                ex);

            _serverReady = false;
        }
    }
    private async void SendButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_generationCts is not null)
        {
            _generationCts.Cancel();

            await RestartOwnedAgentRuntimeAsync();

            return;
        }

        await SendMessageAsync();
    }

    private async void InputBox_PreviewKeyDown(
        object sender,
        KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        if ((Keyboard.Modifiers &
             ModifierKeys.Shift) != 0)
            return;

        e.Handled = true;

        if (_generationCts is null)
            await SendMessageAsync();
    }

    private async Task SendMessageAsync()
    {
        var prompt = InputBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(prompt))
            return;

        if (!_serverReady)
        {
            ChatOutput.Text +=
                "\n\nQwen غير متصل حاليًا.";
            return;
        }

        InputBox.Clear();

        ChatOutput.Text +=
            $"{(ChatOutput.Text.Length > 0 ? "\n\n" : "")}" +
            $"أنت:\n{prompt}\n\nQwen:\n";

        ChatScroll.ScrollToEnd();

        if (!string.IsNullOrWhiteSpace(_projectPath))
        {
            var fastReply =
                TryHandleFolderFastPath(prompt);

            if (!string.IsNullOrWhiteSpace(fastReply))
            {
                ChatOutput.Text += fastReply;
                ChatScroll.ScrollToEnd();
                return;
            }
        }

        _generationCts =
            new CancellationTokenSource();

        SendButton.Content = "إيقاف";
        SendButton.Background =
            new SolidColorBrush(
                (Color)ColorConverter
                .ConvertFromString("#7F1D1D"));

        try
        {
            if (!string.IsNullOrWhiteSpace(_projectPath))
            {
                ChatOutput.Text += "[Agent working...]" + Environment.NewLine;
                ChatScroll.ScrollToEnd();

                await EnsureAgentRuntimeAsync();

                var agentReply = await RunAgentAsync(
                    prompt,
                    _generationCts.Token
                );

                ChatOutput.Text =
                    ChatOutput.Text.Replace(
                        "[Agent working...]" + Environment.NewLine,
                        ""
                    );

                ChatOutput.Text += agentReply;

                return;
            }

            var projectContext = BuildProjectContext(prompt);

            var effectivePrompt =
                string.IsNullOrWhiteSpace(projectContext)
                ? prompt
                : $"""
You are working inside the currently opened software project.

Use the project context below when it is relevant.
Do not pretend you have seen files that are not included in the context.
When referring to code, mention the file path.

{projectContext}

USER REQUEST:
{prompt}
""";

            var body = new
            {
                model = Settings.ConnectionMode == "llama.cpp" ? "qwen3-coder" : Settings.ModelName,
                messages = new[]
                {
                    new
                    {
                        role = "user",
                        content = effectivePrompt
                    }
                },
                temperature = 0.2,
                max_tokens = 4096,
                stream = true
            };

            var json =
                JsonSerializer.Serialize(body);

            using var request =
                new HttpRequestMessage(
                    HttpMethod.Post,
                    $"{ApiBaseUrl}/chat/completions");

            request.Content =
                new StringContent(
                    json,
                    Encoding.UTF8,
                    "application/json");

            using var response =
                await Http.SendAsync(
                    request,
                    HttpCompletionOption
                        .ResponseHeadersRead,
                    _generationCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                var error =
                    await response.Content
                        .ReadAsStringAsync();

                throw new Exception(
                    $"HTTP {(int)response.StatusCode}: {error}");
            }

            await using var stream =
                await response.Content
                    .ReadAsStreamAsync(
                        _generationCts.Token);

            using var reader =
                new StreamReader(stream);

            while (!reader.EndOfStream)
            {
                _generationCts.Token
                    .ThrowIfCancellationRequested();

                var line =
                    await reader.ReadLineAsync();

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (!line.StartsWith("data: "))
                    continue;

                var data =
                    line.Substring(6).Trim();

                if (data == "[DONE]")
                    break;

                try
                {
                    using var doc =
                        JsonDocument.Parse(data);

                    var choices =
                        doc.RootElement
                            .GetProperty("choices");

                    if (choices.GetArrayLength() == 0)
                        continue;

                    var delta =
                        choices[0]
                            .GetProperty("delta");

                    if (!delta.TryGetProperty(
                            "content",
                            out var content))
                        continue;

                    var token =
                        content.GetString();

                    if (string.IsNullOrEmpty(token))
                        continue;

                    ChatOutput.Text += token;
                    ChatScroll.ScrollToEnd();
                }
                catch (JsonException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
            ChatOutput.Text +=
                "\n[تم إيقاف التوليد]";
        }
        catch (Exception ex)
        {
            ChatOutput.Text +=
                $"\n\nخطأ:\n{ex.Message}";
        }
        finally
        {
            _generationCts.Dispose();
            _generationCts = null;

            SendButton.Content = "إرسال";
            SendButton.Background =
                new SolidColorBrush(
                    (Color)ColorConverter
                        .ConvertFromString("#202938"));

            InputBox.Focus();
            ChatScroll.ScrollToEnd();
        }
    }
    private string? TryHandleFolderFastPath(string prompt)
    {
        if (string.IsNullOrWhiteSpace(_projectPath) ||
            !Directory.Exists(_projectPath))
        {
            return null;
        }

        var text =
            prompt.Trim().ToLowerInvariant();

        // Fast Path is ONLY for short, read-only folder fact questions.
        // Any request that may modify files or perform development work
        // must always go to the full Agent.
        var mutationOrDevelopmentRequest =
            text.Contains("اكتب") ||
            text.Contains("اكتب في") ||
            text.Contains("عدل") ||
            text.Contains("عدّل") ||
            text.Contains("تعديل") ||
            text.Contains("أنشئ") ||
            text.Contains("انشئ") ||
            text.Contains("احذف") ||
            text.Contains("نفذ") ||
            text.Contains("نفّذ") ||
            text.Contains("ابني") ||
            text.Contains("ابنِ") ||
            text.Contains("ابدأ") ||
            text.Contains("افتح") ||
            text.Contains("write") ||
            text.Contains("edit") ||
            text.Contains("modify") ||
            text.Contains("create") ||
            text.Contains("delete") ||
            text.Contains("remove") ||
            text.Contains("implement") ||
            text.Contains("build") ||
            text.Contains("execute") ||
            text.Contains("run ") ||
            text.Contains(".md") ||
            text.Contains(".cs") ||
            text.Contains(".py") ||
            text.Contains(".swift") ||
            text.Contains(".json") ||
            text.Contains(".xaml");

        if (mutationOrDevelopmentRequest)
            return null;

        // Long or multi-line prompts are not simple folder-fact questions.
        // Send them to the Agent rather than trying to classify them here.
        if (text.Length > 180 ||
            text.Contains("`n") ||
            text.Contains("`r"))
        {
            return null;
        }

        var asksFileCount =
            text.Contains("عدد الملفات") ||
            (text.Contains("كم") && text.Contains("ملف")) ||
            text.Contains("how many files") ||
            text.Contains("file count");

        var asksFolderCount =
            text.Contains("عدد المجلدات") ||
            (text.Contains("كم") && text.Contains("مجلد")) ||
            text.Contains("how many folders") ||
            text.Contains("folder count") ||
            text.Contains("directory count");

        var asksSize =
            text.Contains("حجم المجلد") ||
            text.Contains("حجم الملفات") ||
            text.Contains("كم الحجم") ||
            text.Contains("كم حجم") ||
            text.Contains("folder size") ||
            text.Contains("total size");

        var asksTypes =
            text.Contains("أنواع الملفات") ||
            text.Contains("انواع الملفات") ||
            text.Contains("امتدادات") ||
            text.Contains("file types") ||
            text.Contains("extensions");

        if (!asksFileCount &&
            !asksFolderCount &&
            !asksSize &&
            !asksTypes)
        {
            return null;
        }

        try
        {
            var recursive =
                text.Contains("كل المجلدات") ||
                text.Contains("المجلدات الفرعية") ||
                text.Contains("داخل المجلدات") ||
                text.Contains("recursive") ||
                text.Contains("all subfolders") ||
                text.Contains("including subfolders");

            var options =
                new EnumerationOptions
                {
                    RecurseSubdirectories = recursive,
                    IgnoreInaccessible = true,
                    ReturnSpecialDirectories = false
                };

            var files =
                Directory
                    .EnumerateFiles(
                        _projectPath,
                        "*",
                        options)
                    .ToArray();

            string[] directories =
                asksFolderCount
                    ? Directory
                        .EnumerateDirectories(
                            _projectPath,
                            "*",
                            options)
                        .ToArray()
                    : Array.Empty<string>();

            long totalBytes = 0;

            if (asksSize)
            {
                foreach (var file in files)
                {
                    try
                    {
                        totalBytes +=
                            new FileInfo(file).Length;
                    }
                    catch
                    {
                    }
                }
            }

            var scope =
                recursive
                    ? "بما فيها المجلدات الفرعية"
                    : "في المجلد الحالي";

            // Fastest common case: user only asked for file count.
            if (asksFileCount &&
                !asksFolderCount &&
                !asksSize &&
                !asksTypes)
            {
                _agentActivity.Clear();
                _agentActivity.Add(
                    new AgentActivityItem(
                        "Folder Facts",
                        scope,
                        true));

                return
                    $"عدد الملفات {scope}: {files.Length:N0}.";
            }

            var answer =
                new List<string>();

            if (asksFileCount)
                answer.Add(
                    $"عدد الملفات {scope}: {files.Length:N0}");

            if (asksFolderCount)
                answer.Add(
                    $"عدد المجلدات {scope}: {directories.Length:N0}");

            if (asksSize)
                answer.Add(
                    $"حجم الملفات {scope}: {FormatFastPathBytes(totalBytes)}");

            if (asksTypes)
            {
                var groups =
                    files
                        .GroupBy(
                            file =>
                            {
                                var ext =
                                    Path.GetExtension(file);

                                return string.IsNullOrWhiteSpace(ext)
                                    ? "[بدون امتداد]"
                                    : ext.ToLowerInvariant();
                            })
                        .OrderByDescending(group => group.Count())
                        .ThenBy(group => group.Key)
                        .ToArray();

                if (groups.Length == 0)
                {
                    answer.Add("أنواع الملفات: لا توجد ملفات.");
                }
                else
                {
                    answer.Add("أنواع الملفات:");

                    foreach (var group in groups)
                    {
                        answer.Add(
                            $"- {group.Key}: {group.Count():N0}");
                    }
                }
            }

            _agentActivity.Clear();
            _agentActivity.Add(
                new AgentActivityItem(
                    "Folder Facts",
                    scope,
                    true));

            return string.Join(
                Environment.NewLine,
                answer);
        }
        catch (Exception ex)
        {
            Services.AppLog.Error(
                "Folder fast-path failed",
                ex);

            // Fall back to Qwen-Agent if deterministic handling fails.
            return null;
        }
    }

    private static string FormatFastPathBytes(long bytes)
    {
        string[] units =
        {
            "B",
            "KB",
            "MB",
            "GB",
            "TB"
        };

        double value = bytes;
        var unit = 0;

        while (value >= 1024 &&
               unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.##} {units[unit]}";
    }
    private void CopyLastButton_Click(object sender, RoutedEventArgs e)
    {
        var text = ChatOutput.Text;

        if (string.IsNullOrWhiteSpace(text))
            return;

        const string marker = "Qwen:";

        var index = text.LastIndexOf(
            marker,
            StringComparison.OrdinalIgnoreCase);

        var value = index >= 0
            ? text[(index + marker.Length)..].Trim()
            : text.Trim();

        if (string.IsNullOrWhiteSpace(value))
            return;

        Clipboard.SetText(value);

        var oldContent = CopyLastButton.Content;
        CopyLastButton.Content = "✓";

        _ = Task.Run(async () =>
        {
            await Task.Delay(900);

            Dispatcher.Invoke(() =>
            {
                CopyLastButton.Content = oldContent;
            });
        });
    }

    private void SaveChat_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Qwen chat (*.txt)|*.txt|Markdown (*.md)|*.md", FileName = "qwen-chat.txt" };
        if (dialog.ShowDialog(this) == true)
            File.WriteAllText(dialog.FileName, ChatOutput.Text, Encoding.UTF8);
    }

    private void OpenChat_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Chat files (*.txt;*.md)|*.txt;*.md|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) == true)
        {
            ChatOutput.Text = File.ReadAllText(dialog.FileName);
            ChatScroll.ScrollToEnd();
        }
    }
    private void TitleBar_MouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState =
                WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;

            return;
        }

        DragMove();
    }

    private void MinimizeButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        WindowState =
            WindowState.Minimized;
    }

    private void MaximizeButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        WindowState =
            WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnClosed(
        EventArgs e)
    {
        try
        {
            _projectWatcher?.Dispose();
            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _generationCts?.Cancel();

            if (_serverProcess is not null &&
                !_serverProcess.HasExited)
            {
                _serverProcess.Kill(
                    entireProcessTree: true);
            }

            if (_backendProcess is not null &&
                !_backendProcess.HasExited)
            {
                _backendProcess.Kill(
                    entireProcessTree: true);
            }

            _toolServer?.Stop();
        }
        catch
        {
        }

        base.OnClosed(e);
    }
}

















