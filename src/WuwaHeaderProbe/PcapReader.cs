using System.Buffers.Binary;

namespace WuwaHeaderProbe;

internal sealed record CapturedFrame(int LinkType, byte[] Data);

internal static class CaptureFileReader
{
    public static IEnumerable<CapturedFrame> Read(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        if (data.Length < 4)
        {
            throw new InvalidDataException("捕获文件太短。");
        }

        if (data[0] == 0x0A && data[1] == 0x0D && data[2] == 0x0D && data[3] == 0x0A)
        {
            return ReadPcapNg(data).ToArray();
        }

        return ReadLegacyPcap(data).ToArray();
    }

    private static IEnumerable<CapturedFrame> ReadPcapNg(byte[] data)
    {
        int offset = 0;
        bool littleEndian = true;
        var interfaces = new List<int>();

        while (offset + 12 <= data.Length)
        {
            bool sectionHeader = data.AsSpan(offset, 4).SequenceEqual(new byte[] { 0x0A, 0x0D, 0x0D, 0x0A });
            if (sectionHeader)
            {
                if (offset + 12 > data.Length)
                {
                    yield break;
                }

                ReadOnlySpan<byte> bom = data.AsSpan(offset + 8, 4);
                if (bom.SequenceEqual(new byte[] { 0x4D, 0x3C, 0x2B, 0x1A }))
                {
                    littleEndian = true;
                }
                else if (bom.SequenceEqual(new byte[] { 0x1A, 0x2B, 0x3C, 0x4D }))
                {
                    littleEndian = false;
                }
                else
                {
                    throw new InvalidDataException("PCAPNG 字节序标记无效。");
                }

                interfaces.Clear();
            }

            uint blockType = sectionHeader ? 0x0A0D0D0A : ReadU32(data, offset, littleEndian);
            uint blockLengthValue = ReadU32(data, offset + 4, littleEndian);
            if (blockLengthValue < 12 || blockLengthValue > int.MaxValue || offset + (int)blockLengthValue > data.Length)
            {
                throw new InvalidDataException($"PCAPNG 块长度无效（偏移 {offset}）。");
            }

            int blockLength = (int)blockLengthValue;
            uint trailingLength = ReadU32(data, offset + blockLength - 4, littleEndian);
            if (trailingLength != blockLengthValue)
            {
                throw new InvalidDataException($"PCAPNG 块首尾长度不一致（偏移 {offset}）。");
            }

            if (blockType == 1 && blockLength >= 20)
            {
                interfaces.Add(ReadU16(data, offset + 8, littleEndian));
            }
            else if (blockType == 6 && blockLength >= 32)
            {
                uint interfaceId = ReadU32(data, offset + 8, littleEndian);
                uint capturedLength = ReadU32(data, offset + 20, littleEndian);
                if (interfaceId < interfaces.Count && capturedLength <= blockLength - 32)
                {
                    yield return new CapturedFrame(interfaces[(int)interfaceId], data.AsSpan(offset + 28, (int)capturedLength).ToArray());
                }
            }
            else if (blockType == 3 && blockLength >= 16 && interfaces.Count > 0)
            {
                int capturedLength = blockLength - 16;
                yield return new CapturedFrame(interfaces[0], data.AsSpan(offset + 12, capturedLength).ToArray());
            }
            else if (blockType == 2 && blockLength >= 32)
            {
                ushort interfaceId = ReadU16(data, offset + 8, littleEndian);
                uint capturedLength = ReadU32(data, offset + 20, littleEndian);
                if (interfaceId < interfaces.Count && capturedLength <= blockLength - 32)
                {
                    yield return new CapturedFrame(interfaces[interfaceId], data.AsSpan(offset + 28, (int)capturedLength).ToArray());
                }
            }

            offset += blockLength;
        }
    }

    private static IEnumerable<CapturedFrame> ReadLegacyPcap(byte[] data)
    {
        if (data.Length < 24)
        {
            throw new InvalidDataException("PCAP 文件头不完整。");
        }

        bool littleEndian;
        if (data.AsSpan(0, 4).SequenceEqual(new byte[] { 0xD4, 0xC3, 0xB2, 0xA1 }) ||
            data.AsSpan(0, 4).SequenceEqual(new byte[] { 0x4D, 0x3C, 0xB2, 0xA1 }))
        {
            littleEndian = true;
        }
        else if (data.AsSpan(0, 4).SequenceEqual(new byte[] { 0xA1, 0xB2, 0xC3, 0xD4 }) ||
                 data.AsSpan(0, 4).SequenceEqual(new byte[] { 0xA1, 0xB2, 0x3C, 0x4D }))
        {
            littleEndian = false;
        }
        else
        {
            throw new InvalidDataException("不是受支持的 PCAP/PCAPNG 文件。");
        }

        uint linkType = ReadU32(data, 20, littleEndian);
        int offset = 24;
        while (offset + 16 <= data.Length)
        {
            uint capturedLength = ReadU32(data, offset + 8, littleEndian);
            offset += 16;
            if (capturedLength > int.MaxValue || offset + (int)capturedLength > data.Length)
            {
                throw new InvalidDataException("PCAP 记录长度超出文件边界。");
            }

            yield return new CapturedFrame((int)linkType, data.AsSpan(offset, (int)capturedLength).ToArray());
            offset += (int)capturedLength;
        }
    }

    private static ushort ReadU16(byte[] data, int offset, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));

    private static uint ReadU32(byte[] data, int offset, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
}
