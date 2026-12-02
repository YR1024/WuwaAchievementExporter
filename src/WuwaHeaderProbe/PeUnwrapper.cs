using System.Buffers.Binary;

namespace WuwaHeaderProbe;

internal static class PeUnwrapper
{
    public static void Unwrap(string inputPath, string outputPath)
    {
        byte[] data = File.ReadAllBytes(inputPath);
        int mzOffset = FindValidPeOffset(data);

        string? directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(outputPath, data.AsSpan(mzOffset).ToArray());
        Console.WriteLine($"已生成 PE 工作副本：移除 {mzOffset} 字节资源前缀，输出 {data.Length - mzOffset} 字节。");
    }

    private static int FindValidPeOffset(byte[] data)
    {
        int limit = Math.Min(data.Length - 64, 4096);
        for (int offset = 0; offset <= limit; offset++)
        {
            if (data[offset] != (byte)'M' || data[offset + 1] != (byte)'Z')
            {
                continue;
            }

            int peRelative = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 0x3c, 4));
            long peOffset = (long)offset + peRelative;
            if (peRelative >= 0x40 && peOffset >= 0 && peOffset <= data.Length - 4 &&
                data[peOffset] == (byte)'P' && data[peOffset + 1] == (byte)'E' &&
                data[peOffset + 2] == 0 && data[peOffset + 3] == 0)
            {
                return offset;
            }
        }

        throw new InvalidDataException("文件前 4096 字节内没有找到有效的 MZ/PE 头。");
    }
}
