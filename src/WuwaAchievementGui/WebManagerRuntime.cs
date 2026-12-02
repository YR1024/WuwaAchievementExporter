using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WuwaAchievementGui;

internal static class WebManagerRuntime
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly ResourceFile[] StaticFiles =
    {
        new("WuwaAchievementGui.Manager.index.html", "index.html"),
        new("WuwaAchievementGui.Manager.app.css", "app.css"),
        new("WuwaAchievementGui.Manager.app.js", "app.js"),
        new("WuwaAchievementGui.Manager.data.data.js", Path.Combine("data", "data.js"))
    };

    private const string EmptyCaptureResource = "WuwaAchievementGui.Manager.data.latest-capture.js";
    private static readonly string LatestCaptureRelativePath = Path.Combine("data", "latest-capture.js");

    public static string DefaultRoot() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WuwaAchievementExporter",
        "manager",
        "3.8");

    public static string EnsureExtracted(string? rootOverride = null)
    {
        string root = ResolveRoot(rootOverride);
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "data"));

        foreach (ResourceFile file in StaticFiles)
        {
            byte[] content = ReadResource(file.ResourceName);
            string target = Path.Combine(root, file.RelativePath);
            if (!FileMatches(target, content)) WriteAtomically(target, content);
        }

        string latestCapture = Path.Combine(root, LatestCaptureRelativePath);
        if (!File.Exists(latestCapture))
        {
            WriteAtomically(latestCapture, ReadResource(EmptyCaptureResource), overwrite: false);
        }

        return Path.Combine(root, "index.html");
    }

    public static void Open(string? rootOverride = null)
    {
        string indexPath = EnsureExtracted(rootOverride);
        // Use the same file URL for both buttons. Automatic import is requested
        // by the capture metadata, not by a query that the shell may discard.
        string target = new Uri(indexPath).AbsoluteUri;
        WindowsShell.OpenAsStandardUser(target, workingDirectory: Path.GetDirectoryName(indexPath));
    }

    public static void ImportAndOpen(string capturePath, string? rootOverride = null)
    {
        PrepareImport(capturePath, rootOverride);
        Open(rootOverride);
    }

    public static string PrepareImport(string capturePath, string? rootOverride = null)
    {
        string fullCapturePath = Path.GetFullPath(capturePath);
        using JsonDocument capture = JsonDocument.Parse(File.ReadAllText(fullCapturePath));
        string compactJson = JsonSerializer.Serialize(capture.RootElement);
        string captureId = Convert.ToHexString(SHA256.HashData(Utf8NoBom.GetBytes(compactJson)));
        string metadata = JsonSerializer.Serialize(new { id = captureId, autoImport = true });
        string script = "window.__WUWA_LATEST_CAPTURE__ = " + compactJson + ";\n"
            + "window.__WUWA_LATEST_CAPTURE_META__ = " + metadata + ";\n";

        string indexPath = EnsureExtracted(rootOverride);
        string latestCapture = Path.Combine(Path.GetDirectoryName(indexPath)!, LatestCaptureRelativePath);
        WriteAtomically(latestCapture, Utf8NoBom.GetBytes(script));
        return latestCapture;
    }

    private static string ResolveRoot(string? rootOverride) => string.IsNullOrWhiteSpace(rootOverride)
        ? DefaultRoot()
        : Path.GetFullPath(rootOverride);

    private static byte[] ReadResource(string name)
    {
        using Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"单文件中缺少本地成就网页资源：{name}");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static bool FileMatches(string path, byte[] expected)
    {
        if (!File.Exists(path)) return false;
        var file = new FileInfo(path);
        if (file.Length != expected.Length) return false;
        byte[] actualHash = SHA256.HashData(File.ReadAllBytes(path));
        byte[] expectedHash = SHA256.HashData(expected);
        return actualHash.AsSpan().SequenceEqual(expectedHash);
    }

    private static void WriteAtomically(string path, byte[] content, bool overwrite = true)
    {
        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory)) throw new InvalidOperationException($"无效输出路径：{path}");
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                32 * 1024,
                FileOptions.WriteThrough))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private sealed record ResourceFile(string ResourceName, string RelativePath);
}
