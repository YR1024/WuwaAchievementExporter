using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;

namespace WuwaHeaderProbe;

internal static class PeImportInspector
{
    public static void Print(string path, IReadOnlyList<string> filters)
    {
        using FileStream stream = File.OpenRead(path);
        using var reader = new PEReader(stream, PEStreamOptions.LeaveOpen);
        PEHeaders headers = reader.PEHeaders;
        PEHeader pe = headers.PEHeader ?? throw new InvalidDataException("文件没有有效 PE 头。");
        byte[] image = reader.GetEntireImage().GetContent().ToArray();
        DirectoryEntry directory = pe.ImportTableDirectory;

        Console.WriteLine($"文件：{path}");
        Console.WriteLine($"架构：{headers.CoffHeader.Machine}；PE32+：{pe.Magic == PEMagic.PE32Plus}；导入目录 RVA=0x{directory.RelativeVirtualAddress:X} size={directory.Size}");
        if (directory.RelativeVirtualAddress == 0 || directory.Size == 0)
        {
            Console.WriteLine("没有导入表。");
            return;
        }

        int descriptorOffset = RvaToOffset(headers, directory.RelativeVirtualAddress);
        bool is64Bit = pe.Magic == PEMagic.PE32Plus;
        int moduleCount = 0;
        int functionCount = 0;
        int shownCount = 0;

        for (int index = 0; ; index++)
        {
            int offset = checked(descriptorOffset + index * 20);
            EnsureRange(image, offset, 20);
            uint originalFirstThunk = ReadUInt32(image, offset);
            uint timeDateStamp = ReadUInt32(image, offset + 4);
            uint forwarderChain = ReadUInt32(image, offset + 8);
            uint nameRva = ReadUInt32(image, offset + 12);
            uint firstThunk = ReadUInt32(image, offset + 16);
            if ((originalFirstThunk | timeDateStamp | forwarderChain | nameRva | firstThunk) == 0)
            {
                break;
            }

            moduleCount++;
            string module = ReadAsciiZ(image, RvaToOffset(headers, checked((int)nameRva)));
            uint thunkRva = originalFirstThunk != 0 ? originalFirstThunk : firstThunk;
            int thunkOffset = RvaToOffset(headers, checked((int)thunkRva));
            int thunkSize = is64Bit ? 8 : 4;

            for (int thunkIndex = 0; ; thunkIndex++)
            {
                int currentOffset = checked(thunkOffset + thunkIndex * thunkSize);
                EnsureRange(image, currentOffset, thunkSize);
                ulong thunk = is64Bit
                    ? BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(currentOffset, 8))
                    : ReadUInt32(image, currentOffset);
                if (thunk == 0)
                {
                    break;
                }

                functionCount++;
                ulong ordinalFlag = is64Bit ? 0x8000000000000000UL : 0x80000000UL;
                string function = (thunk & ordinalFlag) != 0
                    ? $"ordinal:{thunk & 0xffff}"
                    : ReadAsciiZ(image, RvaToOffset(headers, checked((int)thunk)) + 2);

                bool show = filters.Count == 0 || filters.Any(filter =>
                    module.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    function.Contains(filter, StringComparison.OrdinalIgnoreCase));
                if (show)
                {
                    shownCount++;
                    Console.WriteLine($"{module}!{function}");
                }
            }
        }

        Console.WriteLine($"汇总：{moduleCount} 个模块，{functionCount} 个导入，显示 {shownCount} 项。");
    }

    private static uint ReadUInt32(byte[] image, int offset)
    {
        EnsureRange(image, offset, 4);
        return BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(offset, 4));
    }

    private static int RvaToOffset(PEHeaders headers, int rva)
    {
        foreach (SectionHeader section in headers.SectionHeaders)
        {
            int span = Math.Max(section.VirtualSize, section.SizeOfRawData);
            if (rva >= section.VirtualAddress && rva < checked(section.VirtualAddress + span))
            {
                int delta = rva - section.VirtualAddress;
                if (delta >= section.SizeOfRawData)
                {
                    throw new InvalidDataException($"RVA 0x{rva:X} 位于未映射的节尾区域。");
                }

                return checked(section.PointerToRawData + delta);
            }
        }

        PEHeader pe = headers.PEHeader ?? throw new InvalidDataException("文件没有有效 PE 头。");
        if (rva >= 0 && rva < pe.SizeOfHeaders)
        {
            return rva;
        }

        throw new InvalidDataException($"无法把 RVA 0x{rva:X} 映射到文件偏移。");
    }

    private static string ReadAsciiZ(byte[] image, int offset)
    {
        EnsureRange(image, offset, 1);
        int end = offset;
        while (end < image.Length && image[end] != 0)
        {
            end++;
        }

        if (end == image.Length)
        {
            throw new InvalidDataException($"偏移 0x{offset:X} 的字符串没有终止符。");
        }

        return Encoding.ASCII.GetString(image, offset, end - offset);
    }

    private static void EnsureRange(byte[] image, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > image.Length - length)
        {
            throw new InvalidDataException($"读取范围越界：offset=0x{offset:X}, length={length}。");
        }
    }
}
