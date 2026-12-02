using System.Diagnostics;
using System.Reflection;
using Microsoft.Diagnostics.NETCore.Client;

namespace WuwaHeaderProbe;

internal static class ManagedStartupHookAttach
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(500);

    public static void Apply(int processId, string startupHookPath, TimeSpan timeout)
    {
        if (processId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(processId), "进程 PID 必须大于零。");
        }

        startupHookPath = Path.GetFullPath(startupHookPath);
        if (!File.Exists(startupHookPath))
        {
            throw new FileNotFoundException("找不到托管成就钩子。", startupHookPath);
        }

        MethodInfo applyMethod = typeof(DiagnosticsClient).GetMethod(
            "ApplyStartupHook",
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            types: [typeof(string)],
            modifiers: null)
            ?? throw new MissingMethodException(
                typeof(DiagnosticsClient).FullName,
                "ApplyStartupHook(string)");

        DateTime deadline = DateTime.UtcNow.Add(timeout);
        Exception? lastError = null;
        int attempt = 0;

        while (DateTime.UtcNow < deadline)
        {
            attempt++;
            using Process process = Process.GetProcessById(processId);
            if (process.HasExited)
            {
                throw new InvalidOperationException("游戏进程已退出，托管成就钩子尚未加载。");
            }

            try
            {
                var client = new DiagnosticsClient(processId);
                applyMethod.Invoke(client, [startupHookPath]);
                Console.WriteLine($"托管成就钩子已加载到 PID {processId}（第 {attempt} 次连接）。");
                return;
            }
            catch (TargetInvocationException exception)
            {
                lastError = exception.InnerException ?? exception;
            }
            catch (Exception exception)
            {
                lastError = exception;
            }

            Thread.Sleep(RetryDelay);
        }

        string detail = lastError is null
            ? "没有收到运行时响应。"
            : $"{lastError.GetType().Name}: {lastError.Message}";
        throw new TimeoutException($"等待游戏的 .NET 诊断通道超时。最后错误：{detail}", lastError);
    }
}
