using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WuwaHeaderProbe;

namespace WuwaAchievementGui;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        LaunchOptions options;
        try
        {
            options = LaunchOptions.Parse(args);
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "启动参数错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return 2;
        }

        if (options.PreviewPath is not null) return RenderPreview(options);
        if (options.SmokeTest || options.FixtureOutput is not null) return RunAutomatedTest(options);

        var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        return application.Run(new MainWindow(options));
    }

    private static int RunAutomatedTest(LaunchOptions options)
    {
        try
        {
            using BridgeLease bridge = RuntimeBridge.Extract(options.RuntimeRoot);
            if (options.SmokeTest)
            {
                int selfTestCode = AchievementCaptureApi.RunSelfTest();
                if (selfTestCode != 0)
                {
                    throw new InvalidOperationException($"捕获核心自检失败，退出码 {selfTestCode}。");
                }
                string managerIndex = WebManagerRuntime.EnsureExtracted(options.ManagerRoot);
                if (!File.Exists(managerIndex)) throw new InvalidOperationException("本地成就网页释放失败。");
                string managerDirectory = Path.GetDirectoryName(managerIndex)!;
                string syntheticCapture = Path.Combine(managerDirectory, "smoke-capture.json");
                File.WriteAllText(
                    syntheticCapture,
                    "{\"AchievementInfoResponse\":{\"achievement_group_info_list\":[{\"achievement_entry_list\":[{\"id\":100101,\"finish_time\":1,\"is_receive\":true,\"progress\":{\"cur_progress\":1,\"total_progress\":1}}]}]}}",
                    new System.Text.UTF8Encoding(false));
                string latestCapture = WebManagerRuntime.PrepareImport(syntheticCapture, options.ManagerRoot);
                string latestScript = File.ReadAllText(latestCapture);
                if (!latestScript.Contains("window.__WUWA_LATEST_CAPTURE__", StringComparison.Ordinal) ||
                    !latestScript.Contains("\"id\":100101", StringComparison.Ordinal) ||
                    !latestScript.Contains("window.__WUWA_LATEST_CAPTURE_META__", StringComparison.Ordinal) ||
                    !latestScript.Contains("\"autoImport\":true", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("本地成就网页自动导入桥接自检失败。");
                }
                WebManagerRuntime.EnsureExtracted(options.ManagerRoot);
                if (File.ReadAllText(latestCapture) != latestScript)
                    throw new InvalidOperationException("打开网页时不应覆盖最新捕获。");
                WriteStatus(options.StatusPath, "gui_smoke_test=pass");
                return 0;
            }

            string output = Path.GetFullPath(options.FixtureOutput!);
            AchievementCaptureApi.CaptureFixture38(bridge.Path, output, CancellationToken.None);
            WriteStatus(options.StatusPath, $"gui_fixture_test=pass|output={output}");
            return 0;
        }
        catch (Exception exception)
        {
            WriteStatus(options.StatusPath, $"gui_test=fail|{exception.GetType().Name}|{exception.Message}");
            return 1;
        }
    }

    private static int RenderPreview(LaunchOptions options)
    {
        try
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = new MainWindow(options with { AutoStart = false, PreviewPath = null })
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20_000,
                Top = -20_000,
                ShowInTaskbar = false
            };
            window.Show();
            window.UpdateLayout();
            application.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            int width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
            int height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);

            string previewPath = Path.GetFullPath(options.PreviewPath!);
            string? directory = Path.GetDirectoryName(previewPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = new FileStream(previewPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoder.Save(output);
            }

            window.Close();
            application.Shutdown();
            WriteStatus(options.StatusPath, $"gui_preview=pass|output={previewPath}");
            return 0;
        }
        catch (Exception exception)
        {
            WriteStatus(options.StatusPath, $"gui_preview=fail|{exception}");
            return 1;
        }
    }

    private static void WriteStatus(string? path, string message)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(fullPath, message + Environment.NewLine, new System.Text.UTF8Encoding(false));
    }
}

internal sealed record LaunchOptions(
    bool Elevated,
    bool AutoStart,
    bool SmokeTest,
    string? LauncherPath,
    string? OutputDirectory,
    string? FixtureOutput,
    string? PreviewPath,
    string? RuntimeRoot,
    string? ManagerRoot,
    string? StatusPath)
{
    public static LaunchOptions Parse(string[] args)
    {
        bool elevated = false;
        bool autoStart = false;
        bool smokeTest = false;
        string? launcher = null;
        string? output = null;
        string? fixture = null;
        string? preview = null;
        string? runtimeRoot = null;
        string? managerRoot = null;
        string? status = null;

        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            switch (argument.ToLowerInvariant())
            {
                case "--elevated":
                    elevated = true;
                    break;
                case "--autostart":
                    autoStart = true;
                    break;
                case "--smoke-test":
                    smokeTest = true;
                    break;
                case "--launcher":
                    launcher = ReadValue(args, ref index, argument);
                    break;
                case "--output":
                    output = ReadValue(args, ref index, argument);
                    break;
                case "--fixture-test":
                    fixture = ReadValue(args, ref index, argument);
                    break;
                case "--render-preview":
                    preview = ReadValue(args, ref index, argument);
                    break;
                case "--runtime-root":
                    runtimeRoot = ReadValue(args, ref index, argument);
                    break;
                case "--manager-root":
                    managerRoot = ReadValue(args, ref index, argument);
                    break;
                case "--status":
                    status = ReadValue(args, ref index, argument);
                    break;
                default:
                    throw new ArgumentException($"未知参数：{argument}");
            }
        }

        int testModes = (smokeTest ? 1 : 0) + (fixture is not null ? 1 : 0) + (preview is not null ? 1 : 0);
        if (testModes > 1)
        {
            throw new ArgumentException("--smoke-test、--fixture-test 与 --render-preview 只能选择一个。");
        }

        return new LaunchOptions(
            elevated,
            autoStart,
            smokeTest,
            launcher,
            output,
            fixture,
            preview,
            runtimeRoot,
            managerRoot,
            status);
    }

    private static string ReadValue(string[] args, ref int index, string argument)
    {
        if (++index >= args.Length) throw new ArgumentException($"{argument} 缺少参数值。");
        return args[index];
    }
}
