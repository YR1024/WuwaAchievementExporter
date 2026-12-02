using System.Security.Cryptography;
using System.Reflection;

namespace WuwaAchievementGui;

internal static class RuntimeBridge
{
    private const string ResourceName = "WuwaAchievementGui.WuwaAchievementStackCapture.dll";
    private const int ExpectedSize = 9216;
    private const string ExpectedSha256 = "B57CB9137F974AF42AEB733C9C6893CC49BEBD89183275DC05BAC411A8C0A474";

    public static BridgeLease Extract(string? rootOverride = null)
    {
        string root = string.IsNullOrWhiteSpace(rootOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WuwaAchievementExporter",
                "runtime",
                "3.8")
            : Path.GetFullPath(rootOverride);
        string runDirectory = Path.Combine(root, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(runDirectory);
        string bridgePath = Path.Combine(runDirectory, "WuwaAchievementStackCapture.dll");

        using Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("单文件中缺少响应栈桥接资源。");
        using (var target = new FileStream(
            bridgePath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            16 * 1024,
            FileOptions.WriteThrough))
        {
            resource.CopyTo(target);
        }

        Verify(bridgePath);
        return new BridgeLease(runDirectory, bridgePath);
    }

    private static void Verify(string path)
    {
        var file = new FileInfo(path);
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        if (file.Length != ExpectedSize || !hash.Equals(ExpectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"内嵌桥接校验失败：size={file.Length}, sha256={hash}");
        }
    }
}

internal sealed class BridgeLease : IDisposable
{
    private readonly string directory;
    private bool disposed;

    internal BridgeLease(string directory, string path)
    {
        this.directory = directory;
        Path = path;
    }

    public string Path { get; }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            if (File.Exists(Path)) File.Delete(Path);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: false);
        }
        catch
        {
            // DLL 若仍被目标进程短暂占用，保留随机运行目录；下次运行不会复用该文件。
        }
    }
}
