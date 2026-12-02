using System.Text.Json;

namespace WuwaAchievementGui;

internal sealed record ExporterSettings(string? LauncherPath, string? OutputDirectory);

internal static class SettingsStore
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WuwaAchievementExporter",
        "settings.json");

    public static ExporterSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new ExporterSettings(null, null);
            return JsonSerializer.Deserialize<ExporterSettings>(File.ReadAllText(SettingsPath))
                ?? new ExporterSettings(null, null);
        }
        catch
        {
            return new ExporterSettings(null, null);
        }
    }

    public static void Save(ExporterSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(
                SettingsPath,
                JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 设置保存失败不应阻断导出。
        }
    }
}
