using System.Text.Json;

namespace WuwaHeaderProbe;

internal static class AesKeyFileBuilder
{
    public static void Build(string jsonPath, string outputPath)
    {
        using FileStream input = File.OpenRead(jsonPath);
        using JsonDocument document = JsonDocument.Parse(input);
        JsonElement root = document.RootElement;

        var keys = new List<string>();
        AddValidated(keys, root.GetProperty("mainKey").GetString(), "mainKey");

        int index = 0;
        foreach (JsonElement entry in root.GetProperty("dynamicKeys").EnumerateArray())
        {
            AddValidated(keys, entry.GetProperty("key").GetString(), $"dynamicKeys[{index}].key");
            index++;
        }

        string? directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllLines(outputPath, keys);
        Console.WriteLine($"已生成本地资源密钥文件：{keys.Count} 项。未显示密钥内容。");
    }

    private static void AddValidated(List<string> keys, string? value, string source)
    {
        if (value is null || value.Length != 66 || !value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"{source} 不是 0x + 64 位十六进制 AES key。");
        }

        if (!value.AsSpan(2).ToString().All(Uri.IsHexDigit))
        {
            throw new InvalidDataException($"{source} 含非十六进制字符。");
        }

        keys.Add(value);
    }
}
