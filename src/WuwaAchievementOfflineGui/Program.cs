using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace WuwaAchievementOfflineGui;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--smoke-test", var path]) return SmokeTest(path);
        if (args.Length != 0) return 2;

        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WuwaAchievementExporter", "manager", "3.8");
        var app = new Application();
        var panel = new StackPanel { Margin = new Thickness(30) };
        var window = new Window
        {
            Title = "鸣潮成就管理器 · 3.8 离线版", Width = 560, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = new SolidColorBrush(Color.FromRgb(245, 248, 251)), FontFamily = new FontFamily("Microsoft YaHei UI"),
            Content = panel
        };
        panel.Children.Add(new TextBlock { Text = "你的索拉里斯旅程", FontSize = 27, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "3.8 成就目录 · 1,296 项\n查看新增成就，导入已有 JSON，再从网页导出 WuWa Tracker 或泰缇斯格式。",
            TextWrapping = TextWrapping.Wrap, LineHeight = 24, Margin = new Thickness(0, 12, 0, 22)
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(buttons);
        void AddButton(string label, Action action, bool primary = false)
        {
            var button = new Button { Content = label, Padding = new Thickness(16, 10, 16, 10), Margin = new Thickness(0, 0, 10, 0), MinWidth = 126 };
            if (primary)
            {
                button.Background = new SolidColorBrush(Color.FromRgb(22, 104, 199));
                button.Foreground = Brushes.White;
            }
            button.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception error) { MessageBox.Show(window, error.Message, "无法打开成就页面", MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            buttons.Children.Add(button);
        }
        AddButton("打开成就网页", () => OpenPage(root), primary: true);
        AddButton("导入 JSON 并打开", () =>
        {
            var dialog = new OpenFileDialog { Title = "选择成就 JSON", Filter = "JSON 文件 (*.json)|*.json", CheckFileExists = true };
            if (dialog.ShowDialog(window) == true)
            {
                PrepareImport(root, dialog.FileName);
                OpenPage(root, import: true);
            }
        });
        panel.Children.Add(new TextBlock
        {
            Text = "离线版：不启动游戏，也不直接从游戏读取成就。", TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.DimGray, Margin = new Thickness(0, 19, 0, 0)
        });
        return app.Run(window);
    }

    private static readonly (string Resource, string Target)[] Resources =
    [ ("index.html", "index.html"), ("app.js", "app.js"), ("app.css", "app.css"), ("catalog.js", "data/data.js") ];
    private const string ImportTarget = "data/latest-capture.js";

    private static string EnsurePage(string root)
    {
        foreach (var (resource, target) in Resources)
            WriteIfChanged(Path.Combine(root, target), ReadResource(resource));
        string importPath = Path.Combine(root, ImportTarget);
        if (!File.Exists(importPath)) WriteIfChanged(importPath, ReadResource("blank-import.js"));
        return Path.Combine(root, "index.html");
    }

    private static void OpenPage(string root, bool import = false)
    {
        string target = new Uri(EnsurePage(root)).AbsoluteUri + (import ? "?import=latest" : "");
        using var browser = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private static void PrepareImport(string root, string input)
    {
        if (new FileInfo(input).Length > 16 * 1024 * 1024)
            throw new InvalidDataException("成就 JSON 超出 16 MiB，请选择有效的成就存档。");
        using var json = JsonDocument.Parse(File.ReadAllText(input));
        JsonElement value = json.RootElement;
        bool supported = value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().All(id => id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out int n) && n > 0)
            : value.ValueKind == JsonValueKind.Object &&
              (IsGroupList(value, "groups", "achievements") ||
               (value.TryGetProperty("AchievementInfoResponse", out var response) &&
                IsGroupList(response, "achievement_group_info_list", "achievement_entry_list")));
        if (!supported) throw new InvalidDataException("请选择捕获 JSON、可读备份或 WuWa Tracker 的 ID 数组。");

        // Treat imported JSON as data, not a JavaScript object or executable source.
        string quoted = JsonSerializer.Serialize(value.GetRawText());
        EnsurePage(root);
        WriteIfChanged(Path.Combine(root, ImportTarget), Encoding.UTF8.GetBytes($"window.__WUWA_LATEST_CAPTURE__ = JSON.parse({quoted});\n"));
    }

    private static bool IsGroupList(JsonElement root, string groupKey, string entryKey) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(groupKey, out var groups) &&
        groups.ValueKind == JsonValueKind.Array && groups.EnumerateArray().All(g =>
            g.ValueKind == JsonValueKind.Object && g.TryGetProperty(entryKey, out var entries) &&
            entries.ValueKind == JsonValueKind.Array && entries.EnumerateArray().All(item =>
                item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) &&
                id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out int n) && n > 0));

    private static byte[] ReadResource(string name)
    {
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"内置网页缺少资源：{name}");
        using var result = new MemoryStream();
        source.CopyTo(result);
        return result.ToArray();
    }

    private static void WriteIfChanged(string path, byte[] bytes)
    {
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temporary, bytes); File.Move(temporary, path, overwrite: true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static int SmokeTest(string path)
    {
        string parent = Path.GetFullPath(path);
        if (Directory.Exists(parent) || File.Exists(parent)) return 2;
        Directory.CreateDirectory(parent);
        string status = Path.Combine(parent, "status.txt");
        try
        {
            string root = Path.Combine(parent, "page");
            EnsurePage(root);
            string input = Path.Combine(parent, "input.json");
            foreach (string example in new[]
            {
                "{\"AchievementInfoResponse\":{\"achievement_group_info_list\":[{\"achievement_entry_list\":[{\"id\":300170,\"progress\":{\"cur_progress\":46,\"total_progress\":50}}]}]}}",
                "{\"groups\":[{\"achievements\":[{\"id\":200137,\"completed\":true}]}]}"
            })
            {
                File.WriteAllText(input, example);
                PrepareImport(root, input);
            }
            File.WriteAllText(input, "[200137,201541]");
            PrepareImport(root, input);
            string saved = Path.Combine(root, ImportTarget);
            string expected = File.ReadAllText(saved);
            EnsurePage(root);
            File.WriteAllText(input, "{\"unexpected\":true}");
            try { PrepareImport(root, input); throw new InvalidOperationException("错误文件被接受"); }
            catch (InvalidDataException) { }
            if (File.ReadAllText(saved) != expected || !expected.Contains("[200137,201541]", StringComparison.Ordinal))
                throw new InvalidOperationException("导入内容已意外变化");
            File.WriteAllText(status, "offline_gui_smoke=pass");
            return 0;
        }
        catch (Exception error) { File.WriteAllText(status, error.ToString()); return 1; }
    }
}
