using System.Buffers.Binary;
using System.Text;

namespace WuwaHeaderProbe;

internal static class MinidumpScanner
{
    private const uint MinidumpSignature = 0x504D444D;
    private const uint ModuleListStream = 4;
    private const uint MemoryListStream = 5;
    private const uint Memory64ListStream = 9;
    private const int MaxHitsPerNeedle = 25;
    private const int ScanChunkSize = 8 * 1024 * 1024;
    private const int ProtobufOverlap = 1024 * 1024;
    private const int MaxNeedleSize = 16 * 1024 * 1024;

    private sealed record StreamEntry(uint Type, uint Size, uint Rva);
    private sealed record MemoryRange(ulong StartAddress, ulong Size, ulong FileOffset, string Source);
    private sealed record ModuleRange(ulong BaseAddress, ulong Size, string Name);
    private sealed record PatternNeedle(string Name, byte[] Bytes, string Encoding);
    private sealed record TextHit(string Name, string Encoding, ulong Address, ulong FileOffset, string Module);
    private sealed record AchievementCandidate(string Profile, ulong Address, ulong FileOffset, int Length, int Groups, int Entries, string Module);
    private sealed record ScanResult(List<TextHit> TextHits, List<AchievementCandidate> AchievementCandidates);

    public static void Print(string dumpPath, IReadOnlyList<string> needlePaths)
    {
        using DumpReader dump = new(dumpPath);
        IReadOnlyList<StreamEntry> streams = ReadStreams(dump);
        IReadOnlyList<MemoryRange> memoryRanges = ReadMemoryRanges(dump, streams);
        IReadOnlyList<ModuleRange> modules = ReadModules(dump, streams);
        List<PatternNeedle> needles = BuildNeedles(needlePaths);

        Console.WriteLine($"转储：{dumpPath}");
        Console.WriteLine($"文件大小：{dump.Length:N0} 字节；目录流：{streams.Count}");
        Console.WriteLine($"内存区：{memoryRanges.Count:N0}；已保存内存：{memoryRanges.Aggregate(0UL, (sum, range) => sum + range.Size):N0} 字节；模块：{modules.Count:N0}");
        Console.WriteLine("流类型：" + string.Join(", ", streams.GroupBy(stream => stream.Type).OrderBy(group => group.Key).Select(group => $"{StreamName(group.Key)}({group.Count()})")));

        ScanResult result = ScanMemory(dump, memoryRanges, modules, needles);
        if (result.TextHits.Count == 0)
        {
            Console.WriteLine("协议关键词/指定文件：没有在已保存内存区中命中。");
        }
        else
        {
            Console.WriteLine($"协议关键词/指定文件命中：{result.TextHits.Count}");
            foreach (TextHit hit in result.TextHits)
            {
                Console.WriteLine($"  {hit.Name} [{hit.Encoding}] VA=0x{hit.Address:X} 文件偏移=0x{hit.FileOffset:X} 模块={hit.Module}");
            }
        }

        if (result.AchievementCandidates.Count == 0)
        {
            Console.WriteLine("成就 protobuf 候选：0（已检查 3.5 LIVE 与 3.6 候选字段）。");
        }
        else
        {
            Console.WriteLine($"成就 protobuf 候选：{result.AchievementCandidates.Count}");
            foreach (AchievementCandidate candidate in result.AchievementCandidates.Take(50))
            {
                Console.WriteLine($"  profile={candidate.Profile} VA=0x{candidate.Address:X} 文件偏移=0x{candidate.FileOffset:X} 长度={candidate.Length:N0} 组={candidate.Groups} 条目={candidate.Entries} 模块={candidate.Module}");
            }
        }
    }

    private static IReadOnlyList<StreamEntry> ReadStreams(DumpReader dump)
    {
        dump.EnsureRange(0, 32, "MINIDUMP_HEADER");
        if (dump.ReadUInt32(0) != MinidumpSignature)
        {
            throw new InvalidDataException("文件不是有效的 Windows minidump（MDMP 签名不匹配）。");
        }

        uint count = dump.ReadUInt32(8);
        uint directoryRva = dump.ReadUInt32(12);
        if (count > 4096)
        {
            throw new InvalidDataException($"minidump 目录流数量异常：{count}");
        }

        byte[] table = dump.ReadBytes(directoryRva, checked((int)(count * 12UL)), "MINIDUMP_DIRECTORY");
        List<StreamEntry> result = new(checked((int)count));
        for (uint index = 0; index < count; index++)
        {
            int offset = checked((int)(index * 12));
            result.Add(new StreamEntry(
                ReadUInt32(table, offset),
                ReadUInt32(table, offset + 4),
                ReadUInt32(table, offset + 8)));
        }

        return result;
    }

    private static IReadOnlyList<MemoryRange> ReadMemoryRanges(DumpReader dump, IReadOnlyList<StreamEntry> streams)
    {
        List<MemoryRange> ranges = new();

        foreach (StreamEntry stream in streams.Where(stream => stream.Type == MemoryListStream))
        {
            uint count = dump.ReadUInt32(stream.Rva);
            if (count > 4_000_000)
            {
                throw new InvalidDataException($"MemoryListStream 内存区数量异常：{count}");
            }

            byte[] table = dump.ReadBytes(stream.Rva + 4UL, checked((int)(count * 16UL)), "MINIDUMP_MEMORY_LIST");
            for (uint index = 0; index < count; index++)
            {
                int offset = checked((int)(index * 16));
                ulong start = ReadUInt64(table, offset);
                uint size = ReadUInt32(table, offset + 8);
                uint rva = ReadUInt32(table, offset + 12);
                if (size == 0)
                {
                    continue;
                }

                dump.EnsureRange(rva, size, "MINIDUMP_MEMORY_DESCRIPTOR");
                ranges.Add(new MemoryRange(start, size, rva, "MemoryList"));
            }
        }

        foreach (StreamEntry stream in streams.Where(stream => stream.Type == Memory64ListStream))
        {
            ulong count = dump.ReadUInt64(stream.Rva);
            ulong baseRva = dump.ReadUInt64(stream.Rva + 8UL);
            if (count > 4_000_000)
            {
                throw new InvalidDataException($"Memory64ListStream 内存区数量异常：{count}");
            }

            byte[] table = dump.ReadBytes(stream.Rva + 16UL, checked((int)(count * 16UL)), "MINIDUMP_MEMORY64_LIST");
            ulong fileOffset = baseRva;
            for (ulong index = 0; index < count; index++)
            {
                int offset = checked((int)(index * 16));
                ulong start = ReadUInt64(table, offset);
                ulong size = ReadUInt64(table, offset + 8);
                if (size != 0)
                {
                    dump.EnsureRange(fileOffset, size, "MINIDUMP_MEMORY_DESCRIPTOR64");
                    ranges.Add(new MemoryRange(start, size, fileOffset, "Memory64List"));
                }

                fileOffset = checked(fileOffset + size);
            }
        }

        return ranges.OrderBy(range => range.StartAddress).ThenBy(range => range.FileOffset).ToArray();
    }

    private static IReadOnlyList<ModuleRange> ReadModules(DumpReader dump, IReadOnlyList<StreamEntry> streams)
    {
        List<ModuleRange> modules = new();
        foreach (StreamEntry stream in streams.Where(stream => stream.Type == ModuleListStream))
        {
            uint count = dump.ReadUInt32(stream.Rva);
            if (count > 100_000)
            {
                throw new InvalidDataException($"ModuleListStream 模块数量异常：{count}");
            }

            const int moduleSize = 108;
            byte[] table = dump.ReadBytes(stream.Rva + 4UL, checked((int)(count * moduleSize)), "MINIDUMP_MODULE_LIST");
            for (uint index = 0; index < count; index++)
            {
                int offset = checked((int)(index * moduleSize));
                ulong baseAddress = ReadUInt64(table, offset);
                uint imageSize = ReadUInt32(table, offset + 8);
                uint nameRva = ReadUInt32(table, offset + 20);
                modules.Add(new ModuleRange(baseAddress, imageSize, Path.GetFileName(dump.ReadMinidumpString(nameRva))));
            }
        }

        return modules.OrderBy(module => module.BaseAddress).ToArray();
    }

    private static List<PatternNeedle> BuildNeedles(IReadOnlyList<string> needlePaths)
    {
        string[] textNeedles =
        {
            "AchievementInfoResponse",
            "AchievementInfoRequest",
            "ProtoKeyResponse",
            "ProtoKeyRequest",
            "RsaEncryption",
            "LogKuroKcp",
            "KuroNetworkSetting",
            "EnableDump"
        };

        List<PatternNeedle> needles = new();
        foreach (string value in textNeedles)
        {
            needles.Add(new PatternNeedle(value, Encoding.ASCII.GetBytes(value), "ASCII"));
            needles.Add(new PatternNeedle(value, Encoding.Unicode.GetBytes(value), "UTF-16LE"));
        }

        foreach (string path in needlePaths)
        {
            string fullPath = Path.GetFullPath(path);
            FileInfo info = new(fullPath);
            if (info.Length == 0)
            {
                continue;
            }

            if (info.Length > MaxNeedleSize)
            {
                throw new InvalidDataException($"指定比对文件过大（上限 {MaxNeedleSize:N0} 字节）：{fullPath}");
            }

            needles.Add(new PatternNeedle($"文件:{Path.GetFileName(fullPath)}", File.ReadAllBytes(fullPath), "原始字节"));
        }

        return needles;
    }

    private static ScanResult ScanMemory(
        DumpReader dump,
        IReadOnlyList<MemoryRange> ranges,
        IReadOnlyList<ModuleRange> modules,
        IReadOnlyList<PatternNeedle> needles)
    {
        List<TextHit> textHits = new();
        List<AchievementCandidate> candidates = new();
        HashSet<string> textHitKeys = new(StringComparer.Ordinal);
        HashSet<string> candidateKeys = new(StringComparer.Ordinal);
        int[] needleHitCounts = new int[needles.Count];
        int maximumNeedleLength = needles.Count == 0 ? 1 : needles.Max(needle => needle.Bytes.Length);
        int overlap = Math.Max(ProtobufOverlap, maximumNeedleLength - 1);
        byte[] buffer = new byte[checked(ScanChunkSize + overlap)];
        ulong totalMemory = ranges.Aggregate(0UL, (sum, range) => sum + range.Size);
        ulong scannedMemory = 0;
        ulong nextProgress = 1024UL * 1024 * 1024;

        foreach (MemoryRange range in ranges)
        {
            ulong consumed = 0;
            int carry = 0;
            while (consumed < range.Size)
            {
                int take = checked((int)Math.Min((ulong)ScanChunkSize, range.Size - consumed));
                dump.ReadExactly(range.FileOffset + consumed, buffer.AsSpan(carry, take));
                int validLength = carry + take;
                ulong chunkRelativeBase = consumed - (ulong)carry;
                ReadOnlySpan<byte> chunk = buffer.AsSpan(0, validLength);

                for (int needleIndex = 0; needleIndex < needles.Count; needleIndex++)
                {
                    if (needleHitCounts[needleIndex] >= MaxHitsPerNeedle)
                    {
                        continue;
                    }

                    PatternNeedle needle = needles[needleIndex];
                    int searchOffset = 0;
                    while (searchOffset <= chunk.Length - needle.Bytes.Length && needleHitCounts[needleIndex] < MaxHitsPerNeedle)
                    {
                        int relative = chunk[searchOffset..].IndexOf(needle.Bytes);
                        if (relative < 0)
                        {
                            break;
                        }

                        int index = searchOffset + relative;
                        ulong address = range.StartAddress + chunkRelativeBase + (ulong)index;
                        string key = $"{needleIndex}:{address:X}";
                        if (textHitKeys.Add(key))
                        {
                            textHits.Add(new TextHit(
                                needle.Name,
                                needle.Encoding,
                                address,
                                range.FileOffset + chunkRelativeBase + (ulong)index,
                                FindModule(modules, address)));
                            needleHitCounts[needleIndex]++;
                        }

                        searchOffset = index + Math.Max(1, needle.Bytes.Length);
                    }
                }

                foreach (AchievementProtocolProfile protocolProfile in AchievementProtocolProfiles.All)
                {
                    FindAchievementCandidatesInChunk(
                        chunk,
                        range,
                        chunkRelativeBase,
                        modules,
                        protocolProfile,
                        candidateKeys,
                        candidates);
                }

                int nextCarry = Math.Min(overlap, validLength);
                Buffer.BlockCopy(buffer, validLength - nextCarry, buffer, 0, nextCarry);
                consumed += (ulong)take;
                carry = nextCarry;
                scannedMemory += (ulong)take;
                if (totalMemory >= 2UL * 1024 * 1024 * 1024 && scannedMemory >= nextProgress)
                {
                    Console.WriteLine($"扫描进度：{scannedMemory * 100.0 / totalMemory:F1}%（{scannedMemory / 1024.0 / 1024 / 1024:F1}/{totalMemory / 1024.0 / 1024 / 1024:F1} GB）");
                    nextProgress += 1024UL * 1024 * 1024;
                }
            }
        }

        return new ScanResult(
            textHits.OrderBy(hit => hit.Address).ToList(),
            candidates.OrderByDescending(candidate => candidate.Entries).ThenByDescending(candidate => candidate.Groups).ThenBy(candidate => candidate.Address).Take(200).ToList());
    }

    private static void FindAchievementCandidatesInChunk(
        ReadOnlySpan<byte> memory,
        MemoryRange range,
        ulong chunkRelativeBase,
        IReadOnlyList<ModuleRange> modules,
        AchievementProtocolProfile protocolProfile,
        HashSet<string> candidateKeys,
        List<AchievementCandidate> candidates)
    {
        byte groupTag = protocolProfile.GroupInfoListTag;
        int searchOffset = 0;
        while (searchOffset < memory.Length)
        {
            int relative = memory[searchOffset..].IndexOf(groupTag);
            if (relative < 0)
            {
                break;
            }

            int index = searchOffset + relative;
            int position = index;
            int groups = 0;
            int entries = 0;
            while (position < memory.Length && memory[position] == groupTag)
            {
                int lengthOffset = position + 1;
                if (!TryReadVarint(memory, ref lengthOffset, out ulong groupLength) || groupLength > 1_000_000)
                {
                    break;
                }

                ulong groupEnd64 = (ulong)lengthOffset + groupLength;
                if (groupEnd64 > (ulong)memory.Length)
                {
                    break;
                }

                int groupEnd = checked((int)groupEnd64);
                if (!TryValidateAchievementGroup(memory[lengthOffset..groupEnd], out int groupEntries))
                {
                    break;
                }

                groups++;
                entries += groupEntries;
                position = groupEnd;
            }

            if (groups >= 3 && entries >= 20)
            {
                ulong address = range.StartAddress + chunkRelativeBase + (ulong)index;
                string candidateKey = $"{protocolProfile.ProtobufLabel}:{address:X}";
                if (candidateKeys.Add(candidateKey))
                {
                    candidates.Add(new AchievementCandidate(
                        protocolProfile.ProtobufLabel,
                        address,
                        range.FileOffset + chunkRelativeBase + (ulong)index,
                        position - index,
                        groups,
                        entries,
                        FindModule(modules, address)));
                }

                searchOffset = Math.Max(index + 1, position);
            }
            else
            {
                searchOffset = index + 1;
            }
        }
    }

    private static bool TryValidateAchievementGroup(ReadOnlySpan<byte> message, out int achievementEntries)
    {
        achievementEntries = 0;
        bool hasGroupEntry = false;
        int position = 0;

        while (position < message.Length)
        {
            if (!TryReadVarint(message, ref position, out ulong key))
            {
                return false;
            }

            uint field = (uint)(key >> 3);
            uint wire = (uint)(key & 7);
            if (wire != 2 || (field != 1 && field != 2) || !TryReadVarint(message, ref position, out ulong length) || (ulong)position + length > (ulong)message.Length)
            {
                return false;
            }

            int end = checked((int)((ulong)position + length));
            ReadOnlySpan<byte> nested = message[position..end];
            if (field == 1)
            {
                if (hasGroupEntry || !TryValidateScalarMessage(nested, 3, requireId: true))
                {
                    return false;
                }

                hasGroupEntry = true;
            }
            else
            {
                if (!TryValidateAchievementEntry(nested))
                {
                    return false;
                }

                achievementEntries++;
            }

            position = end;
        }

        return hasGroupEntry && achievementEntries > 0;
    }

    private static bool TryValidateAchievementEntry(ReadOnlySpan<byte> message)
    {
        bool hasId = false;
        int position = 0;
        while (position < message.Length)
        {
            if (!TryReadVarint(message, ref position, out ulong key))
            {
                return false;
            }

            uint field = (uint)(key >> 3);
            uint wire = (uint)(key & 7);
            if (field is >= 1 and <= 3 && wire == 0)
            {
                if (!TryReadVarint(message, ref position, out ulong value))
                {
                    return false;
                }

                if (field == 1)
                {
                    if (hasId || value == 0 || value > int.MaxValue)
                    {
                        return false;
                    }

                    hasId = true;
                }
                else if (field == 3 && value > 1)
                {
                    return false;
                }
            }
            else if (field == 4 && wire == 2)
            {
                if (!TryReadVarint(message, ref position, out ulong length) || (ulong)position + length > (ulong)message.Length)
                {
                    return false;
                }

                int end = checked((int)((ulong)position + length));
                if (!TryValidateScalarMessage(message[position..end], 2, requireId: false))
                {
                    return false;
                }

                position = end;
            }
            else
            {
                return false;
            }
        }

        return hasId;
    }

    private static bool TryValidateScalarMessage(ReadOnlySpan<byte> message, uint maxField, bool requireId)
    {
        bool hasId = false;
        int position = 0;
        while (position < message.Length)
        {
            if (!TryReadVarint(message, ref position, out ulong key))
            {
                return false;
            }

            uint field = (uint)(key >> 3);
            uint wire = (uint)(key & 7);
            if (wire != 0 || field == 0 || field > maxField || !TryReadVarint(message, ref position, out ulong value))
            {
                return false;
            }

            if (field == 1)
            {
                if (hasId || (requireId && (value == 0 || value > int.MaxValue)))
                {
                    return false;
                }

                hasId = true;
            }
            else if (field == 3 && value > 1)
            {
                return false;
            }
        }

        return !requireId || hasId;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int position, out ulong value)
    {
        value = 0;
        for (int shift = 0; shift < 64 && position < data.Length; shift += 7)
        {
            byte current = data[position++];
            value |= (ulong)(current & 0x7F) << shift;
            if ((current & 0x80) == 0)
            {
                return true;
            }
        }

        return false;
    }

    private static string FindModule(IReadOnlyList<ModuleRange> modules, ulong address)
    {
        foreach (ModuleRange module in modules)
        {
            if (address >= module.BaseAddress && address - module.BaseAddress < module.Size)
            {
                return module.Name;
            }
        }

        return "<heap/unknown>";
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));

    private static ulong ReadUInt64(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset, 8));

    private static string StreamName(uint type) => type switch
    {
        3 => "ThreadList",
        ModuleListStream => "ModuleList",
        MemoryListStream => "MemoryList",
        6 => "Exception",
        7 => "SystemInfo",
        8 => "ThreadExList",
        Memory64ListStream => "Memory64List",
        10 => "CommentA",
        11 => "CommentW",
        12 => "HandleData",
        15 => "UnloadedModuleList",
        16 => "MiscInfo",
        17 => "MemoryInfoList",
        18 => "ThreadInfoList",
        19 => "HandleOperationList",
        _ => $"Stream{type}"
    };

    private sealed class DumpReader : IDisposable
    {
        private readonly FileStream stream;

        public DumpReader(string path)
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024, FileOptions.RandomAccess);
        }

        public ulong Length => checked((ulong)stream.Length);

        public uint ReadUInt32(ulong offset)
        {
            Span<byte> bytes = stackalloc byte[4];
            ReadExactly(offset, bytes);
            return BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        }

        public ulong ReadUInt64(ulong offset)
        {
            Span<byte> bytes = stackalloc byte[8];
            ReadExactly(offset, bytes);
            return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        }

        public byte[] ReadBytes(ulong offset, int count, string label)
        {
            EnsureRange(offset, checked((ulong)count), label);
            byte[] bytes = new byte[count];
            ReadExactly(offset, bytes);
            return bytes;
        }

        public void ReadExactly(ulong offset, Span<byte> destination)
        {
            EnsureRange(offset, checked((ulong)destination.Length), "读取");
            stream.Position = checked((long)offset);
            int read = 0;
            while (read < destination.Length)
            {
                int current = stream.Read(destination[read..]);
                if (current == 0)
                {
                    throw new EndOfStreamException("读取 minidump 时意外到达文件末尾。");
                }

                read += current;
            }
        }

        public string ReadMinidumpString(uint rva)
        {
            uint byteLength = ReadUInt32(rva);
            byte[] bytes = ReadBytes(rva + 4UL, checked((int)byteLength), "MINIDUMP_STRING");
            return Encoding.Unicode.GetString(bytes);
        }

        public void EnsureRange(ulong offset, ulong size, string label)
        {
            if (offset > Length || size > Length - offset)
            {
                throw new InvalidDataException($"{label} 超出 minidump 文件范围（offset=0x{offset:X}, size={size}）。");
            }
        }

        public void Dispose() => stream.Dispose();
    }
}
