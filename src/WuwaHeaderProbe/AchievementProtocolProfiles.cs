namespace WuwaHeaderProbe;

internal sealed record AchievementProtocolProfile(
    string Label,
    string ProtobufLabel,
    bool IsLiveConfirmed,
    bool UpdateIdsLiveConfirmed,
    ushort InfoRequestId,
    ushort InfoResponseId,
    ushort UpdateRequestId,
    ushort UpdateResponseId,
    uint GroupInfoListField,
    uint StarCountField,
    uint FinishCountField)
{
    public byte GroupInfoListTag => checked((byte)((GroupInfoListField << 3) | 2));
}

internal readonly record struct AchievementMessageInfo(
    AchievementProtocolProfile Profile,
    string Name,
    bool IsTarget,
    string DisplayLabel);

internal static class AchievementProtocolProfiles
{
    public static AchievementProtocolProfile Version35Live { get; } = new(
        "3.5 LIVE",
        "3.5 LIVE",
        IsLiveConfirmed: true,
        UpdateIdsLiveConfirmed: true,
        InfoRequestId: 19007,
        InfoResponseId: 18549,
        UpdateRequestId: 21640,
        UpdateResponseId: 18616,
        GroupInfoListField: 14,
        StarCountField: 8,
        FinishCountField: 11);

    public static AchievementProtocolProfile Version36Live { get; } = new(
        "3.6 LIVE",
        "3.6 候选字段",
        IsLiveConfirmed: true,
        UpdateIdsLiveConfirmed: false,
        InfoRequestId: 18849,
        InfoResponseId: 28221,
        UpdateRequestId: 25344,
        UpdateResponseId: 27285,
        GroupInfoListField: 5,
        StarCountField: 10,
        FinishCountField: 13);

    // Extracted from the installed 3.7.16 Aki.Protocol.dll; confirmed by the 2026-10-24 live capture (52 groups / 1381 entries).
    public static AchievementProtocolProfile Version37Live { get; } = new(
        "3.7 LIVE", "3.7 LIVE", true, false,
        23322, 26649, 29393, 21082, 9, 4, 1);

    // Installed Resource/3.8.15 protocol; live validation is tracked independently.
    public static AchievementProtocolProfile Version38Candidate { get; } = new(
        "3.8 candidate", "3.8 resource verified", false, false,
        22315, 19753, 28975, 22115, 12, 10, 2);

    public static IReadOnlyList<AchievementProtocolProfile> All { get; } =
    [
        Version35Live,
        Version36Live,
        Version37Live,
        Version38Candidate
    ];

    public static bool TryGetProfile(string value, out AchievementProtocolProfile profile)
    {
        string normalized = value.Trim().ToLowerInvariant().Replace("-", string.Empty).Replace(".", string.Empty);
        if (normalized is "35" or "35live")
        {
            profile = Version35Live;
            return true;
        }

        if (normalized is "36" or "36live")
        {
            profile = Version36Live;
            return true;
        }

        if (normalized is "37" or "37candidate" or "37live")
        {
            profile = Version37Live;
            return true;
        }

        if (normalized is "38" or "38candidate")
        {
            profile = Version38Candidate;
            return true;
        }
        profile = null!;
        return false;
    }

    public static bool TryGetMessage(ushort messageId, out AchievementMessageInfo info)
    {
        foreach (AchievementProtocolProfile profile in All)
        {
            if (messageId == profile.InfoRequestId)
            {
                info = new AchievementMessageInfo(profile, "AchievementInfoRequest", IsTarget: true, profile.Label);
                return true;
            }

            if (messageId == profile.InfoResponseId)
            {
                info = new AchievementMessageInfo(profile, "AchievementInfoResponse", IsTarget: true, profile.Label);
                return true;
            }

            if (messageId == profile.UpdateRequestId)
            {
                string label = profile.UpdateIdsLiveConfirmed ? profile.Label : $"{profile.Label}（更新编号候选）";
                info = new AchievementMessageInfo(profile, "UpdateAchievementInfoRequest", IsTarget: false, label);
                return true;
            }

            if (messageId == profile.UpdateResponseId)
            {
                string label = profile.UpdateIdsLiveConfirmed ? profile.Label : $"{profile.Label}（更新编号候选）";
                info = new AchievementMessageInfo(profile, "UpdateAchievementInfoResponse", IsTarget: false, label);
                return true;
            }
        }

        info = default;
        return false;
    }
}
