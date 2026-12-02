namespace WuwaHeaderProbe;

internal readonly record struct AchievementProtobufSlice(
    int Offset,
    int Length,
    int Groups,
    int Entries);

internal static class AchievementProtobufCarver
{
    public static IReadOnlyList<AchievementProtobufSlice> FindCandidates(
        ReadOnlySpan<byte> memory,
        AchievementProtocolProfile profile,
        int minimumGroups = 3,
        int minimumEntries = 20)
    {
        var candidates = new List<AchievementProtobufSlice>();
        byte groupTag = profile.GroupInfoListTag;
        int searchOffset = 0;

        while (searchOffset < memory.Length)
        {
            int relative = memory[searchOffset..].IndexOf(groupTag);
            if (relative < 0) break;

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

                ulong groupEndValue = (ulong)lengthOffset + groupLength;
                if (groupEndValue > (ulong)memory.Length) break;

                int groupEnd = checked((int)groupEndValue);
                if (!TryValidateAchievementGroup(memory[lengthOffset..groupEnd], out int groupEntries)) break;

                groups++;
                entries += groupEntries;
                position = groupEnd;
            }

            if (groups >= minimumGroups && entries >= minimumEntries)
            {
                ConsumeTrailingCounts(memory, profile, ref position);
                candidates.Add(new AchievementProtobufSlice(index, position - index, groups, entries));
                searchOffset = Math.Max(index + 1, position);
            }
            else
            {
                searchOffset = index + 1;
            }
        }

        return candidates;
    }

    private static void ConsumeTrailingCounts(
        ReadOnlySpan<byte> memory,
        AchievementProtocolProfile profile,
        ref int position)
    {
        bool hasStarCount = false;
        bool hasFinishCount = false;
        for (int fieldIndex = 0; fieldIndex < 2 && position < memory.Length; fieldIndex++)
        {
            int candidatePosition = position;
            if (!TryReadVarint(memory, ref candidatePosition, out ulong key)) break;

            uint field = (uint)(key >> 3);
            uint wire = (uint)(key & 7);
            bool isStarCount = field == profile.StarCountField && !hasStarCount;
            bool isFinishCount = field == profile.FinishCountField && !hasFinishCount;
            if (wire != 0 || (!isStarCount && !isFinishCount) ||
                !TryReadVarint(memory, ref candidatePosition, out _))
            {
                break;
            }

            hasStarCount |= isStarCount;
            hasFinishCount |= isFinishCount;
            position = candidatePosition;
        }
    }

    private static bool TryValidateAchievementGroup(ReadOnlySpan<byte> message, out int achievementEntries)
    {
        achievementEntries = 0;
        bool hasGroupEntry = false;
        int position = 0;

        while (position < message.Length)
        {
            if (!TryReadVarint(message, ref position, out ulong key)) return false;

            uint field = (uint)(key >> 3);
            uint wire = (uint)(key & 7);
            if (wire != 2 || (field != 1 && field != 2) ||
                !TryReadVarint(message, ref position, out ulong length) ||
                (ulong)position + length > (ulong)message.Length)
            {
                return false;
            }

            int end = checked((int)((ulong)position + length));
            ReadOnlySpan<byte> nested = message[position..end];
            if (field == 1)
            {
                if (hasGroupEntry || !TryValidateScalarMessage(nested, 3, requireId: true)) return false;
                hasGroupEntry = true;
            }
            else
            {
                if (!TryValidateAchievementEntry(nested)) return false;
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
            if (!TryReadVarint(message, ref position, out ulong key)) return false;

            uint field = (uint)(key >> 3);
            uint wire = (uint)(key & 7);
            if (field is >= 1 and <= 3 && wire == 0)
            {
                if (!TryReadVarint(message, ref position, out ulong value)) return false;
                if (field == 1)
                {
                    if (hasId || value == 0 || value > int.MaxValue) return false;
                    hasId = true;
                }
                else if (field == 3 && value > 1)
                {
                    return false;
                }
            }
            else if (field == 4 && wire == 2)
            {
                if (!TryReadVarint(message, ref position, out ulong length) ||
                    (ulong)position + length > (ulong)message.Length)
                {
                    return false;
                }

                int end = checked((int)((ulong)position + length));
                if (!TryValidateScalarMessage(message[position..end], 2, requireId: false)) return false;
                position = end;
            }
            else
            {
                return false;
            }
        }

        return hasId;
    }

    private static bool TryValidateScalarMessage(ReadOnlySpan<byte> message, uint maximumField, bool requireId)
    {
        bool hasId = false;
        int position = 0;
        while (position < message.Length)
        {
            if (!TryReadVarint(message, ref position, out ulong key)) return false;

            uint field = (uint)(key >> 3);
            uint wire = (uint)(key & 7);
            if (wire != 0 || field == 0 || field > maximumField ||
                !TryReadVarint(message, ref position, out ulong value))
            {
                return false;
            }

            if (field == 1)
            {
                if (hasId || (requireId && (value == 0 || value > int.MaxValue))) return false;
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
            if ((current & 0x80) == 0) return true;
        }

        return false;
    }
}
