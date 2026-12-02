using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WuwaHeaderProbe;

internal static class AchievementResponseExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void ExportFile(
        string decompressedPayloadPath,
        AchievementProtocolProfile profile,
        string outputPath)
    {
        byte[] payload = File.ReadAllBytes(decompressedPayloadPath);
        AchievementInfoResponseExport response = Parse(payload, profile);
        WriteFile(response, outputPath);

        int achievementCount = response.AchievementGroupInfoList.Sum(group => group.AchievementEntryList.Count);
        Console.WriteLine($"成就解析成功：{response.AchievementGroupInfoList.Count} 组，{achievementCount} 条成就");
        Console.WriteLine($"完成数：{response.FinishedAchievementNum ?? 0}；星声：{response.AchievementFinishedStar ?? 0}");
        Console.WriteLine($"协议：{profile.ProtobufLabel}");
        Console.WriteLine($"JSON：{outputPath}");
    }

    internal static AchievementInfoResponseExport Parse(
        ReadOnlySpan<byte> payload,
        AchievementProtocolProfile profile)
    {
        var groups = new List<AchievementGroupInfoExport>();
        int? finishedStar = null;
        int? finishedCount = null;
        var reader = new ProtoReader(payload, "AchievementInfoResponse");

        while (reader.TryReadTag(out int field, out int wireType))
        {
            if (field == profile.GroupInfoListField && wireType == 2)
            {
                groups.Add(ParseGroupInfo(reader.ReadBytes()));
            }
            else if (field == profile.StarCountField && wireType == 0)
            {
                finishedStar = unchecked((int)reader.ReadVarint());
            }
            else if (field == profile.FinishCountField && wireType == 0)
            {
                finishedCount = unchecked((int)reader.ReadVarint());
            }
            else
            {
                reader.SkipField(wireType);
            }
        }

        return new AchievementInfoResponseExport(groups, finishedStar, finishedCount);
    }

    internal static string Serialize(AchievementInfoResponseExport response) =>
        JsonSerializer.Serialize(new SpectroAchievementExport(response), JsonOptions);

    internal static void WriteFile(AchievementInfoResponseExport response, string outputPath)
    {
        string? outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outputDirectory)) Directory.CreateDirectory(outputDirectory);
        File.WriteAllText(outputPath, Serialize(response), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static AchievementGroupInfoExport ParseGroupInfo(ReadOnlySpan<byte> payload)
    {
        AchievementGroupEntryExport? groupEntry = null;
        var achievements = new List<AchievementEntryExport>();
        var reader = new ProtoReader(payload, "AchievementGroupInfo");

        while (reader.TryReadTag(out int field, out int wireType))
        {
            if (field == 1 && wireType == 2)
            {
                groupEntry = ParseGroupEntry(reader.ReadBytes());
            }
            else if (field == 2 && wireType == 2)
            {
                achievements.Add(ParseAchievementEntry(reader.ReadBytes()));
            }
            else
            {
                reader.SkipField(wireType);
            }
        }

        return new AchievementGroupInfoExport(groupEntry, achievements);
    }

    private static AchievementGroupEntryExport ParseGroupEntry(ReadOnlySpan<byte> payload)
    {
        int? id = null;
        uint? finishTime = null;
        bool? isReceive = null;
        var reader = new ProtoReader(payload, "AchievementGroupEntry");

        while (reader.TryReadTag(out int field, out int wireType))
        {
            if (field == 1 && wireType == 0) id = unchecked((int)reader.ReadVarint());
            else if (field == 2 && wireType == 0) finishTime = unchecked((uint)reader.ReadVarint());
            else if (field == 3 && wireType == 0) isReceive = reader.ReadVarint() != 0;
            else reader.SkipField(wireType);
        }

        return new AchievementGroupEntryExport(id, finishTime, isReceive);
    }

    private static AchievementEntryExport ParseAchievementEntry(ReadOnlySpan<byte> payload)
    {
        int? id = null;
        uint? finishTime = null;
        bool? isReceive = null;
        AchievementProgressExport? progress = null;
        var reader = new ProtoReader(payload, "AchievementEntry");

        while (reader.TryReadTag(out int field, out int wireType))
        {
            if (field == 1 && wireType == 0) id = unchecked((int)reader.ReadVarint());
            else if (field == 2 && wireType == 0) finishTime = unchecked((uint)reader.ReadVarint());
            else if (field == 3 && wireType == 0) isReceive = reader.ReadVarint() != 0;
            else if (field == 4 && wireType == 2) progress = ParseProgress(reader.ReadBytes());
            else reader.SkipField(wireType);
        }

        return new AchievementEntryExport(id, finishTime, isReceive, progress);
    }

    private static AchievementProgressExport ParseProgress(ReadOnlySpan<byte> payload)
    {
        int? current = null;
        int? total = null;
        var reader = new ProtoReader(payload, "AchievementProgress");

        while (reader.TryReadTag(out int field, out int wireType))
        {
            if (field == 1 && wireType == 0) current = unchecked((int)reader.ReadVarint());
            else if (field == 2 && wireType == 0) total = unchecked((int)reader.ReadVarint());
            else reader.SkipField(wireType);
        }

        return new AchievementProgressExport(current, total);
    }

    private ref struct ProtoReader
    {
        private readonly ReadOnlySpan<byte> data;
        private readonly string messageName;
        private int offset;

        public ProtoReader(ReadOnlySpan<byte> data, string messageName)
        {
            this.data = data;
            this.messageName = messageName;
            offset = 0;
        }

        public bool TryReadTag(out int field, out int wireType)
        {
            if (offset == data.Length)
            {
                field = 0;
                wireType = 0;
                return false;
            }

            ulong tag = ReadVarint();
            field = checked((int)(tag >> 3));
            wireType = (int)(tag & 7);
            if (field == 0) throw Invalid("字段编号不能为 0");
            return true;
        }

        public ulong ReadVarint()
        {
            ulong value = 0;
            for (int shift = 0; shift < 64; shift += 7)
            {
                if (offset >= data.Length) throw Invalid("varint 在消息末尾被截断");
                byte current = data[offset++];
                value |= (ulong)(current & 0x7F) << shift;
                if ((current & 0x80) == 0) return value;
            }

            throw Invalid("varint 超过 10 字节");
        }

        public ReadOnlySpan<byte> ReadBytes()
        {
            ulong lengthValue = ReadVarint();
            int remaining = data.Length - offset;
            if (lengthValue > (ulong)remaining) throw Invalid("length-delimited 字段超出消息边界");
            int length = (int)lengthValue;
            ReadOnlySpan<byte> value = data.Slice(offset, length);
            offset += length;
            return value;
        }

        public void SkipField(int wireType)
        {
            switch (wireType)
            {
                case 0:
                    ReadVarint();
                    break;
                case 1:
                    SkipBytes(8);
                    break;
                case 2:
                    ReadBytes();
                    break;
                case 5:
                    SkipBytes(4);
                    break;
                default:
                    throw Invalid($"不支持 wire type {wireType}");
            }
        }

        private void SkipBytes(int count)
        {
            if (count > data.Length - offset) throw Invalid("固定长度字段超出消息边界");
            offset += count;
        }

        private InvalidDataException Invalid(string detail) =>
            new($"{messageName} protobuf 无效（偏移 {offset}）：{detail}。");
    }
}

internal sealed record SpectroAchievementExport(
    [property: JsonPropertyName("AchievementInfoResponse")]
    AchievementInfoResponseExport AchievementInfoResponse);

internal sealed record AchievementInfoResponseExport(
    [property: JsonPropertyName("achievement_group_info_list")]
    IReadOnlyList<AchievementGroupInfoExport> AchievementGroupInfoList,
    [property: JsonPropertyName("achievement_finished_star")]
    int? AchievementFinishedStar,
    [property: JsonPropertyName("finished_achievement_num")]
    int? FinishedAchievementNum);

internal sealed record AchievementGroupInfoExport(
    [property: JsonPropertyName("achievement_group_entry")]
    AchievementGroupEntryExport? AchievementGroupEntry,
    [property: JsonPropertyName("achievement_entry_list")]
    IReadOnlyList<AchievementEntryExport> AchievementEntryList);

internal sealed record AchievementGroupEntryExport(
    [property: JsonPropertyName("id")] int? Id,
    [property: JsonPropertyName("finish_time")] uint? FinishTime,
    [property: JsonPropertyName("is_receive")] bool? IsReceive);

internal sealed record AchievementEntryExport(
    [property: JsonPropertyName("id")] int? Id,
    [property: JsonPropertyName("finish_time")] uint? FinishTime,
    [property: JsonPropertyName("is_receive")] bool? IsReceive,
    [property: JsonPropertyName("progress")] AchievementProgressExport? Progress);

internal sealed record AchievementProgressExport(
    [property: JsonPropertyName("cur_progress")] int? CurProgress,
    [property: JsonPropertyName("total_progress")] int? TotalProgress);
