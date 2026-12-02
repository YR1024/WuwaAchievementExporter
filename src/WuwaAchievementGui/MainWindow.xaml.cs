using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using Microsoft.Win32;
using WuwaHeaderProbe;

namespace WuwaAchievementGui;

public partial class MainWindow : Window
{
    private static readonly Brush StepIdleBackground = new SolidColorBrush(Color.FromRgb(247, 248, 250));
    private static readonly Brush StepIdleBorder = new SolidColorBrush(Color.FromRgb(217, 222, 230));
    private static readonly Brush StepIdleForeground = new SolidColorBrush(Color.FromRgb(103, 113, 132));
    private static readonly Brush StepActiveBackground = new SolidColorBrush(Color.FromRgb(234, 243, 255));
    private static readonly Brush StepActiveBorder = new SolidColorBrush(Color.FromRgb(124, 181, 255));
    private static readonly Brush StepActiveForeground = new SolidColorBrush(Color.FromRgb(22, 119, 255));
    private static readonly Brush StepCompleteBackground = new SolidColorBrush(Color.FromRgb(22, 119, 255));
    private static readonly Brush StepCompleteBorder = new SolidColorBrush(Color.FromRgb(196, 222, 255));
    private static readonly Brush White = Brushes.White;

    private readonly LaunchOptions options;
    private readonly string managerRoot;
    private CancellationTokenSource? captureCancellation;
    private bool busy;
    private string? lastResultDirectory;

    internal MainWindow(LaunchOptions options)
    {
        this.options = options;
        managerRoot = string.IsNullOrWhiteSpace(options.ManagerRoot)
            ? WebManagerRuntime.DefaultRoot()
            : Path.GetFullPath(options.ManagerRoot);

        InitializeComponent();
        LoadInitialValues();
        SetStage(ExportStage.Ready);
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        StateChanged += (_, _) => UpdateMaximizeGlyph();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        if (!options.AutoStart) return;
        await Task.Delay(250);
        await StartWorkflowAsync();
    }

    private void LoadInitialValues()
    {
        ExporterSettings settings = SettingsStore.Load();
        LauncherTextBox.Text = FirstExistingFile(options.LauncherPath, settings.LauncherPath)
            ?? FindLauncher()
            ?? string.Empty;
        OutputTextBox.Text = FirstNonEmpty(options.OutputDirectory, settings.OutputDirectory)
            ?? DefaultOutputDirectory();
        OpenOutputButton.IsEnabled = Directory.Exists(OutputTextBox.Text);

        AppendLog(IsAdministrator()
            ? "已获得捕获所需权限。"
            : "界面以普通权限运行；点击“开始导出”时才会请求一次管理员权限。");
    }

    private async void StartButton_Click(object sender, RoutedEventArgs eventArgs) => await StartWorkflowAsync();

    private async Task StartWorkflowAsync()
    {
        if (busy) return;
        string launcher = LauncherTextBox.Text.Trim();
        string outputDirectory = OutputTextBox.Text.Trim();
        if (!File.Exists(launcher))
        {
            ShowValidationError("请选择有效的鸣潮官方 launcher.exe。", LauncherTextBox);
            return;
        }
        if (!Path.GetFileName(launcher).Equals("launcher.exe", StringComparison.OrdinalIgnoreCase))
        {
            ShowValidationError("选择的文件不是 launcher.exe。", LauncherTextBox);
            return;
        }
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            ShowValidationError("请选择成就 JSON 保存目录。", OutputTextBox);
            return;
        }
        if (IsGameRunning())
        {
            MessageBox.Show("游戏已经运行。请正常退出游戏后再开始导出。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        launcher = Path.GetFullPath(launcher);
        outputDirectory = Path.GetFullPath(outputDirectory);
        SettingsStore.Save(new ExporterSettings(launcher, outputDirectory));

        if (!IsAdministrator())
        {
            try
            {
                RelaunchElevated(launcher, outputDirectory, managerRoot);
                SetSummary("已转交管理员窗口", "管理员窗口启动后，本窗口将关闭。", SummaryTone.Info);
                AppendLog("管理员窗口启动后，本窗口将关闭。");
                Close();
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
            {
                SetSummary("已取消权限请求", "没有启动或读取游戏。", SummaryTone.Warning);
                AppendLog("用户取消了 UAC；没有启动或读取游戏。", isError: true);
            }
            catch (Exception exception)
            {
                ShowFailure("无法启动管理员窗口", exception);
            }
            return;
        }

        await RunCaptureAsync(launcher, outputDirectory);
    }

    private async Task RunCaptureAsync(string launcher, string outputDirectory)
    {
        SetBusy(true);
        SetStage(ExportStage.Preparing);
        captureCancellation = new CancellationTokenSource();
        string timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string outputPath = Path.Combine(outputDirectory, $"{timestamp}-achievements-{AchievementCaptureApi.SupportedVersion}.json");
        string logPath = Path.Combine(outputDirectory, $"{timestamp}-export.log");
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;

        try
        {
            Directory.CreateDirectory(outputDirectory);
            using BridgeLease bridge = RuntimeBridge.Extract();
            using var logFile = new StreamWriter(logPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            using var logWriter = new UiLogWriter(line => AppendLog(line), logFile);
            Console.SetOut(logWriter);
            Console.SetError(logWriter);

            AppendLog($"输出文件：{outputPath}");
            AppendLog("桥接资源校验通过；使用鸣潮 3.8 精确映像门禁与资源核验协议（待实机验证）。");
            SetStage(ExportStage.Launching);
            WindowsShell.OpenAsStandardUser(launcher, workingDirectory: Path.GetDirectoryName(launcher));
            SetStage(ExportStage.Reading);

            await Task.Run(
                () => AchievementCaptureApi.CaptureVersion38(
                    bridge.Path,
                    outputPath,
                    captureCancellation.Token),
                captureCancellation.Token);

            SetStage(ExportStage.Saving);
            (int groups, int entries) = ReadCaptureSummary(outputPath);
            lastResultDirectory = outputDirectory;
            OpenOutputButton.IsEnabled = true;
            AppendLog($"导出成功：{outputPath}");
            SetStage(ExportStage.Complete, groups, entries);

            MessageBoxResult openManager = MessageBox.Show(
                $"成就导出成功。\n\n{groups} 组 / {entries} 条记录\n文件：{outputPath}\n\n是否立即导入并打开本地成就管理器？",
                Title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (openManager == MessageBoxResult.Yes)
            {
                TryImportAndOpenManager(outputPath);
            }
        }
        catch (OperationCanceledException)
        {
            SetSummary("已取消等待", "没有生成新的完整成就文件。", SummaryTone.Warning);
            AppendLog("已取消；没有生成新的完整成就文件。", isError: true);
        }
        catch (Exception exception)
        {
            SetSummary("导出失败", exception.Message, SummaryTone.Error);
            ShowFailure("成就导出失败", exception, logPath);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            captureCancellation.Dispose();
            captureCancellation = null;
            SetBusy(false);
        }
    }

    private void TryImportAndOpenManager(string outputPath)
    {
        try
        {
            WebManagerRuntime.ImportAndOpen(outputPath, managerRoot);
            AppendLog("已准备最新成就并打开网页；网页将自动导入，请查看页面完成数。");
        }
        catch (Exception exception)
        {
            AppendLog($"本地管理器打开失败：{exception.Message}", isError: true);
            MessageBox.Show(
                $"成就 JSON 已成功保存，但本地管理器没有打开。\n\n{exception.Message}",
                "本地管理器",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        LauncherTextBox.IsEnabled = !value;
        OutputTextBox.IsEnabled = !value;
        BrowseLauncherButton.IsEnabled = !value;
        DetectLauncherButton.IsEnabled = !value;
        BrowseOutputButton.IsEnabled = !value;
        StartButton.IsEnabled = !value;
        CancelButton.IsEnabled = value;
        BusyProgress.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetStage(ExportStage stage, int groups = 0, int entries = 0)
    {
        StepVisual[] steps =
        {
            new(StepPrepareCircle, StepPrepareIcon, StepPrepareTitle),
            new(StepLaunchCircle, StepLaunchIcon, StepLaunchTitle),
            new(StepReadCircle, StepReadIcon, StepReadTitle),
            new(StepSaveCircle, StepSaveIcon, StepSaveTitle)
        };

        int activeIndex = stage switch
        {
            ExportStage.Preparing => 0,
            ExportStage.Launching => 1,
            ExportStage.Reading => 2,
            ExportStage.Saving => 3,
            ExportStage.Complete => 4,
            _ => 0
        };
        for (int index = 0; index < steps.Length; index++)
        {
            bool complete = stage == ExportStage.Ready ? index == 0 : index < activeIndex || stage == ExportStage.Complete;
            bool active = index == activeIndex && stage is not ExportStage.Ready and not ExportStage.Complete;
            ApplyStepVisual(steps[index], complete, active);
        }

        switch (stage)
        {
            case ExportStage.Ready:
                SetSummary("准备就绪", "请确认设置无误后开始导出。", SummaryTone.Info);
                break;
            case ExportStage.Preparing:
                SetSummary("正在准备", "正在校验桥接资源与保存目录。", SummaryTone.Info);
                break;
            case ExportStage.Launching:
                SetSummary("等待启动游戏", "请在官方启动器中点击开始游戏并正常登录。", SummaryTone.Info);
                break;
            case ExportStage.Reading:
                SetSummary("正在读取成就", "保持游戏正常登录，工具会自动识别成就响应。", SummaryTone.Info);
                break;
            case ExportStage.Saving:
                SetSummary("正在保存文件", "成就响应已取得，正在写入 JSON。", SummaryTone.Info);
                break;
            case ExportStage.Complete:
                SetSummary("导出成功", $"已保存 {groups} 组 / {entries} 条记录。", SummaryTone.Success);
                break;
        }
    }

    private static void ApplyStepVisual(StepVisual step, bool complete, bool active)
    {
        step.Circle.Background = complete ? StepCompleteBackground : active ? StepActiveBackground : StepIdleBackground;
        step.Circle.BorderBrush = complete ? StepCompleteBorder : active ? StepActiveBorder : StepIdleBorder;
        step.Circle.BorderThickness = complete ? new Thickness(4) : new Thickness(1);
        step.Icon.Foreground = complete ? White : active ? StepActiveForeground : StepIdleForeground;
        step.Title.Foreground = active || complete ? StepActiveForeground : StepIdleForeground;
        step.Title.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void SetSummary(string title, string detail, SummaryTone tone)
    {
        (Color background, Color border, Color foreground, SymbolRegular icon) = tone switch
        {
            SummaryTone.Success => (Color.FromRgb(236, 253, 245), Color.FromRgb(110, 218, 167), Color.FromRgb(19, 134, 92), SymbolRegular.Checkmark24),
            SummaryTone.Warning => (Color.FromRgb(255, 249, 235), Color.FromRgb(245, 198, 100), Color.FromRgb(171, 103, 15), SymbolRegular.Warning24),
            SummaryTone.Error => (Color.FromRgb(255, 241, 241), Color.FromRgb(242, 157, 157), Color.FromRgb(197, 54, 54), SymbolRegular.ErrorCircle24),
            _ => (Color.FromRgb(239, 246, 255), Color.FromRgb(168, 206, 255), Color.FromRgb(22, 107, 216), SymbolRegular.Checkmark24)
        };
        StatusSummaryBorder.Background = new SolidColorBrush(background);
        StatusSummaryBorder.BorderBrush = new SolidColorBrush(border);
        StatusSummaryIcon.Symbol = icon;
        StatusSummaryIconCircle.Background = new SolidColorBrush(foreground);
        StatusTitleText.Text = title;
        StatusTitleText.Foreground = new SolidColorBrush(foreground);
        StatusDetailText.Text = detail;
    }

    private void AppendLog(string message, bool isError = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action<string, bool>(AppendLog), message, isError);
            return;
        }
        string prefix = isError ? "● " : "• ";
        LogTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {prefix}{message}{Environment.NewLine}");
        LogTextBox.ScrollToEnd();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        if (captureCancellation is null) return;
        CancelButton.IsEnabled = false;
        SetSummary("正在取消…", "请稍候，正在安全停止等待。", SummaryTone.Warning);
        captureCancellation.Cancel();
    }

    private void BrowseLauncherButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择鸣潮官方 launcher.exe",
            Filter = "鸣潮启动器 (launcher.exe)|launcher.exe|可执行文件 (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = File.Exists(LauncherTextBox.Text) ? Path.GetDirectoryName(LauncherTextBox.Text) : null
        };
        if (dialog.ShowDialog(this) == true) LauncherTextBox.Text = dialog.FileName;
    }

    private void DetectLauncherButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        string? launcher = FindLauncher();
        if (launcher is null)
        {
            MessageBox.Show("没有在常见安装位置找到 launcher.exe，请点击“选择…”手动指定。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        LauncherTextBox.Text = launcher;
        AppendLog($"已找到官方启动器：{launcher}");
    }

    private void BrowseOutputButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择成就 JSON 保存目录",
            Multiselect = false,
            InitialDirectory = Directory.Exists(OutputTextBox.Text) ? OutputTextBox.Text : DefaultOutputDirectory()
        };
        if (dialog.ShowDialog(this) == true)
        {
            OutputTextBox.Text = dialog.FolderName;
            OpenOutputButton.IsEnabled = true;
        }
    }

    private void OpenOutputButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        string directory = lastResultDirectory ?? OutputTextBox.Text.Trim();
        if (!Directory.Exists(directory))
        {
            MessageBox.Show("保存目录尚不存在。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        WindowsShell.OpenAsStandardUser("explorer.exe", $"\"{directory}\"");
    }

    private void ViewManagerButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        try
        {
            WebManagerRuntime.Open(managerRoot);
            AppendLog("已打开本地成就管理器。");
        }
        catch (Exception exception)
        {
            ShowFailure("无法打开本地成就管理器", exception);
        }
    }

    private void HelpButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        MessageBox.Show(
            "1. 选择鸣潮官方 launcher.exe。\n2. 选择成就 JSON 保存目录。\n3. 点击“开始导出”，按提示正常登录游戏。\n\n“查看本地成就”始终可用；导出成功后也可以直接导入并打开。",
            "使用说明",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private static void ShowValidationError(string message, Control control)
    {
        MessageBox.Show(message, "需要检查", MessageBoxButton.OK, MessageBoxImage.Warning);
        control.Focus();
    }

    private void ShowFailure(string title, Exception exception, string? logPath = null)
    {
        AppendLog($"{title}：{exception.Message}", isError: true);
        string logHint = string.IsNullOrWhiteSpace(logPath) ? string.Empty : $"\n\n日志：{logPath}";
        MessageBox.Show(exception.Message + logHint, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs eventArgs)
    {
        if (!busy) return;
        eventArgs.Cancel = true;
        captureCancellation?.Cancel();
        SetSummary("正在取消…", "完成安全停止后窗口会自动恢复。", SummaryTone.Warning);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs eventArgs)
    {
        if (eventArgs.ChangedButton != MouseButton.Left) return;
        if (eventArgs.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        DragMove();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs eventArgs) => WindowState = WindowState.Minimized;
    private void MaximizeButton_Click(object sender, RoutedEventArgs eventArgs) => ToggleMaximize();
    private void CloseButton_Click(object sender, RoutedEventArgs eventArgs) => Close();

    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized
        ? WindowState.Normal
        : WindowState.Maximized;

    private void UpdateMaximizeGlyph()
    {
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private static void RelaunchElevated(string launcher, string outputDirectory, string managerRoot)
    {
        string executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法确定当前导出器路径。");
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = true,
            Verb = "runas"
        };
        startInfo.ArgumentList.Add("--elevated");
        startInfo.ArgumentList.Add("--autostart");
        startInfo.ArgumentList.Add("--launcher");
        startInfo.ArgumentList.Add(launcher);
        startInfo.ArgumentList.Add("--output");
        startInfo.ArgumentList.Add(outputDirectory);
        startInfo.ArgumentList.Add("--manager-root");
        startInfo.ArgumentList.Add(managerRoot);
        _ = Process.Start(startInfo) ?? throw new InvalidOperationException("管理员窗口没有启动。");
    }

    private static bool IsAdministrator()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool IsGameRunning()
    {
        Process[] processes = Process.GetProcessesByName("Client-Win64-Shipping");
        try { return processes.Length > 0; }
        finally
        {
            foreach (Process process in processes) process.Dispose();
        }
    }

    private static string? FindLauncher()
    {
        var candidates = new List<string>();
        foreach (DriveInfo drive in DriveInfo.GetDrives().Where(item => item.IsReady))
        {
            candidates.Add(Path.Combine(drive.RootDirectory.FullName, "Games", "Wuthering Waves", "launcher.exe"));
        }
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Wuthering Waves", "launcher.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Wuthering Waves", "launcher.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string DefaultOutputDirectory()
    {
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
        {
            documents = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }
        return Path.Combine(documents, "鸣潮成就导出", "captures");
    }

    private static string? FirstExistingFile(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value) && File.Exists(value));

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static (int Groups, int Entries) ReadCaptureSummary(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement groups = document.RootElement
            .GetProperty("AchievementInfoResponse")
            .GetProperty("achievement_group_info_list");
        int entries = groups.EnumerateArray().Sum(group => group.GetProperty("achievement_entry_list").GetArrayLength());
        return (groups.GetArrayLength(), entries);
    }

    private sealed record StepVisual(Border Circle, SymbolIcon Icon, TextBlock Title);

    private enum ExportStage
    {
        Ready,
        Preparing,
        Launching,
        Reading,
        Saving,
        Complete
    }

    private enum SummaryTone
    {
        Info,
        Success,
        Warning,
        Error
    }
}
