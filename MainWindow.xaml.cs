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

    private const string ServerExe = @"C:\llama.cpp\llama-server.exe";
    private const int PreferredLlamaPort = 8080;
    private const int PreferredToolServerPort = 8099;
    private const int PreferredBackendPort = 8091;

    private string BaseUrl { get; set; } = $"http://127.0.0.1:{PreferredLlamaPort}";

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
            await StartServerAsync();
        };
    }

    private string? FindModel()
    {
        var downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");

        return Directory.GetFiles(
            downloads,
            "*UD-IQ3_XXS*.gguf",
            SearchOption.TopDirectoryOnly)
            .FirstOrDefault();
    }

    private async Task StartServerAsync()
    {
        SetStatus("جاري تشغيل Qwen...", "#F59E0B");

        try
        {
            await StartLlamaServerAsync();

            SetStatus("جاري تشغيل Qwen-Agent...", "#F59E0B");
            StartToolServer();
            await StartAgentBackendAsync();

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
        BaseUrl = $"http://127.0.0.1:{PreferredLlamaPort}";

        if (await IsUrlHealthyAsync($"{BaseUrl}/health"))
        {
            // Already running (started outside the app, or a previous
            // instance we don't own) - reuse it rather than starting a
            // second copy on a different port.
            return;
        }

        var model = FindModel();

        if (!File.Exists(ServerExe))
            throw new FileNotFoundException(
                "لم يتم العثور على llama-server.exe",
                ServerExe);

        if (model is null)
            throw new FileNotFoundException(
                "لم يتم العثور على UD-IQ3_XXS في Downloads.");

        var port =
            Services.RuntimeConfig.IsPortFree(PreferredLlamaPort)
                ? PreferredLlamaPort
                : Services.RuntimeConfig.FindFreePort(PreferredLlamaPort + 1);

        BaseUrl = $"http://127.0.0.1:{port}";

        var args =
            $"-m \"{model}\" " +
            "--gpu-layers all " +
            "--ctx-size 8192 " +
            "--cache-type-k q8_0 " +
            "--cache-type-v q8_0 " +
            "--flash-attn on " +
            "--fit off " +
            "--jinja " +
            "--host 127.0.0.1 " +
            $"--port {port}";

        var psi = new ProcessStartInfo
        {
            FileName = ServerExe,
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
            $"--llama-url \"{BaseUrl}/v1\" " +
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

        RefreshProjectTree();
        StartProjectWatcher(path);
        _ = StartIndexingAsync(path);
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

    private async void SendButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_generationCts is not null)
        {
            _generationCts.Cancel();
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
                model = "qwen3-coder",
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
                    $"{BaseUrl}/v1/chat/completions");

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










