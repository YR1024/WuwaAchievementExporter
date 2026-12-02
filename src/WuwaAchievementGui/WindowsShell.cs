using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WuwaAchievementGui;

internal static class WindowsShell
{
    public static void OpenAsStandardUser(string target, string? arguments = null, string? workingDirectory = null)
    {
        Type? shellType = Type.GetTypeFromProgID("Shell.Application");
        object? shellObject = shellType is null ? null : Activator.CreateInstance(shellType);
        if (shellObject is not null)
        {
            try
            {
                dynamic shell = shellObject;
                _ = shell.ShellExecute(
                    target,
                    arguments ?? string.Empty,
                    workingDirectory ?? string.Empty,
                    "open",
                    1);
                return;
            }
            finally
            {
                if (Marshal.IsComObject(shellObject)) Marshal.FinalReleaseComObject(shellObject);
            }
        }

        _ = Process.Start(new ProcessStartInfo
        {
            FileName = target,
            Arguments = arguments ?? string.Empty,
            WorkingDirectory = workingDirectory ?? string.Empty,
            UseShellExecute = true
        }) ?? throw new InvalidOperationException($"无法打开：{target}");
    }
}
