using Microsoft.Win32;
using QwenLocal.Services;
using System.Windows;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Collections.Generic;

namespace QwenLocal;

public partial class ModelSetupWindow : Window
{
    public ModelSetupWindow(ModelSettings settings)
    {
        InitializeComponent();
        ServerBox.Text = settings.ServerExecutable ?? ModelSettingsStore.DiscoverServer() ?? "";
        ModelBox.Text = settings.ModelFile ?? ModelSettingsStore.DiscoverModel() ?? "";
        EndpointBox.Text = ModelSettingsStore.NormalizeEndpoint(settings.EndpointUrl);
        ModelNameBox.Text = settings.ModelName == "local-model" ? "" : settings.ModelName;
        ProfileNameBox.Text = settings.ProfileName;
        ContextSizeBox.Text = settings.ContextSize.ToString();
        GpuLayersBox.Text = settings.GpuLayers.ToString();
        FlashAttentionBox.IsChecked = settings.FlashAttention;
        ModeBox.SelectedValue = settings.ConnectionMode;
        PopulateLocalModels();
        PopulateProfiles();
        UpdateModelEstimate();
        UpdateModeVisibility();
    }

    public ModelSettings Settings => new()
    {
        ProfileName = string.IsNullOrWhiteSpace(ProfileNameBox.Text) ? "الافتراضي" : ProfileNameBox.Text.Trim(),
        ConnectionMode = (ModeBox.SelectedValue as string) ?? "llama.cpp",
        ServerExecutable = ServerBox.Text.Trim(),
        ModelFile = ModelBox.Text.Trim(),
        EndpointUrl = ModelSettingsStore.NormalizeEndpoint(EndpointBox.Text),
        ModelName = ModelNameBox.Text.Trim(),
        ContextSize = int.TryParse(ContextSizeBox.Text, out var contextSize) ? contextSize : 16384,
        GpuLayers = int.TryParse(GpuLayersBox.Text, out var gpuLayers) ? gpuLayers : -1,
        FlashAttention = FlashAttentionBox.IsChecked == true
    };

    private void ModeBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateModeVisibility();

    private void UpdateModeVisibility()
    {
        var local = (ModeBox.SelectedValue as string) == "llama.cpp";
        ServerGrid.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        ModelGrid.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        EndpointGrid.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ChooseServer_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "llama-server.exe|llama-server.exe|Executables (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) == true) ServerBox.Text = dialog.FileName;
    }

    private void ChooseModel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "GGUF models (*.gguf)|*.gguf|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) == true) ModelBox.Text = dialog.FileName;
    }

    private void PopulateLocalModels()
    {
        LocalModelsList.Items.Clear();
        foreach (var model in ModelSettingsStore.FindLocalModels())
            LocalModelsList.Items.Add(model);
    }

    private void RefreshModels_Click(object sender, RoutedEventArgs e)
    {
        var selected = ModelBox.Text;
        PopulateLocalModels();
        ModelBox.Text = selected;
        UpdateModelEstimate();
    }

    private void PopulateProfiles()
    {
        ProfileListBox.Items.Clear();
        foreach (var profile in ModelSettingsStore.LoadProfiles())
            ProfileListBox.Items.Add(profile.Name);
        if (ProfileListBox.Items.Count > 0)
            ProfileListBox.SelectedIndex = 0;
    }

    private void LoadProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileListBox.SelectedItem is not string name)
            return;
        var profile = ModelSettingsStore.LoadProfiles()
            .FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (profile is null) return;
        var settings = profile.Settings;
        ProfileNameBox.Text = profile.Name;
        ModeBox.SelectedValue = settings.ConnectionMode;
        ServerBox.Text = settings.ServerExecutable ?? "";
        ModelBox.Text = settings.ModelFile ?? "";
        EndpointBox.Text = settings.EndpointUrl;
        ModelNameBox.Text = settings.ModelName;
        ContextSizeBox.Text = settings.ContextSize.ToString();
        GpuLayersBox.Text = settings.GpuLayers.ToString();
        FlashAttentionBox.IsChecked = settings.FlashAttention;
        UpdateModeVisibility();
        UpdateModelEstimate();
    }

    private void LocalModelsList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (LocalModelsList.SelectedItem is string value)
            ModelBox.Text = value[(value.IndexOf("  —  ", StringComparison.Ordinal) + 5)..];
        UpdateModelEstimate();
    }

    private void ModelBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdateModelEstimate();

    private void ContextSizeBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdateModelEstimate();

    private void UpdateModelEstimate()
    {
        var path = ModelBox.Text.Trim();
        if (!File.Exists(path))
        {
            ModelEstimateText.Text = "اختر نموذج GGUF لعرض تقدير الموارد.";
            return;
        }

        var modelBytes = new FileInfo(path).Length;
        var context = int.TryParse(ContextSizeBox.Text, out var value) ? value : 16384;
        var estimatedBytes = modelBytes * 1.15 + Math.Max(0, context) * 4096L;
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        ModelEstimateText.Text =
            $"تقدير الذاكرة: {FormatBytes(estimatedBytes)} تقريبًا | المساحة الحرة: {FormatBytes(drive.AvailableFreeSpace)}. " +
            "التقدير تقريبي ولا يقيس VRAM الفعلية.";
    }

    private static string FormatBytes(double bytes)
    {
        var units = new[] { "B", "MB", "GB", "TB" };
        var unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }
        return $"{bytes:0.##} {units[unit]}";
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        var normalizedEndpoint = ModelSettingsStore.NormalizeEndpoint(EndpointBox.Text);
        if (!Uri.TryCreate(normalizedEndpoint, UriKind.Absolute, out var endpoint) ||
            !ModelSettingsStore.IsLocalEndpoint(normalizedEndpoint))
        {
            ConnectionResult.Text = "استخدم عنوان خادم محلي مثل localhost أو 127.0.0.1.";
            ConnectionResult.Foreground = System.Windows.Media.Brushes.IndianRed;
            return;
        }

        ConnectionResult.Text = "جاري الاختبار...";
        ConnectionResult.Foreground = System.Windows.Media.Brushes.Goldenrod;

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var response = await http.GetAsync($"{endpoint.ToString().TrimEnd('/')}/models");
            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                var modelIds = new List<string>();
                try
                {
                    using var document = JsonDocument.Parse(body);
                    if (document.RootElement.TryGetProperty("data", out var data) &&
                        data.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in data.EnumerateArray())
                        {
                            if (item.TryGetProperty("id", out var id) &&
                                !string.IsNullOrWhiteSpace(id.GetString()))
                                modelIds.Add(id.GetString()!);
                        }
                    }
                }
                catch (JsonException)
                {
                    // A successful health response is still useful even if the
                    // provider returns a non-standard models payload.
                }

                if (string.IsNullOrWhiteSpace(ModelNameBox.Text) && modelIds.Count > 0)
                    ModelNameBox.Text = modelIds[0];

                ConnectionResult.Text = modelIds.Count > 0
                    ? $"الاتصال ناجح. تم العثور على {modelIds.Count} نموذج/نماذج." 
                    : "الاتصال ناجح، لكن الخادم لم يعلن أسماء نماذج.";
                ConnectionResult.Foreground = System.Windows.Media.Brushes.LightGreen;
            }
            else
            {
                ConnectionResult.Text = $"الخادم رد بالحالة HTTP {(int)response.StatusCode}.";
                ConnectionResult.Foreground = System.Windows.Media.Brushes.IndianRed;
            }
        }
        catch (Exception ex)
        {
            ConnectionResult.Text = $"تعذر الاتصال: {ex.Message}";
            ConnectionResult.Foreground = System.Windows.Media.Brushes.IndianRed;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var settings = Settings;
        if (settings.ConnectionMode == "llama.cpp" &&
            (!File.Exists(settings.ServerExecutable) || !File.Exists(settings.ModelFile)))
        {
            MessageBox.Show(this, "تحقق من اختيار llama-server.exe وملف GGUF موجودين.", "إعداد غير مكتمل", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (settings.ConnectionMode == "llama.cpp" &&
            !string.Equals(Path.GetExtension(settings.ModelFile), ".gguf", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "اختر ملف نموذج بصيغة GGUF.", "إعداد غير مكتمل", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (settings.ConnectionMode == "llama.cpp" &&
            (settings.ContextSize < 512 || settings.ContextSize > 262144 || settings.GpuLayers < -1))
        {
            MessageBox.Show(this, "تحقق من حجم السياق وطبقات GPU. حجم السياق بين 512 و262144، وطبقات GPU تبدأ من -1.", "إعداد غير مكتمل", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (settings.ConnectionMode != "llama.cpp" &&
            (!Uri.TryCreate(settings.EndpointUrl, UriKind.Absolute, out var endpoint) ||
             !ModelSettingsStore.IsLocalEndpoint(settings.EndpointUrl) ||
             string.IsNullOrWhiteSpace(settings.ModelName)))
        {
            MessageBox.Show(this, "استخدم خادمًا محليًا على جهاز العميل وتحقق من اسم النموذج.", "إعداد غير مكتمل", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ModelSettingsStore.Save(settings);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        var settings = Settings;
        if (string.IsNullOrWhiteSpace(settings.ProfileName))
        {
            MessageBox.Show(this, "اكتب اسمًا لملف الإعداد.", "اسم غير صالح", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ModelSettingsStore.SaveProfile(new ModelProfile { Name = settings.ProfileName, Settings = settings });
        MessageBox.Show(this, "تم حفظ ملف الإعداد ويمكن استخدامه لاحقًا.", "تم الحفظ", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
