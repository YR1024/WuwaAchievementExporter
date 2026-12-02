namespace WuwaHeaderProbe;

public static class AchievementCaptureApi
{
    public const string SupportedVersion = "3.8";

    public static void CaptureVersion38(string bridgePath, string outputPath, CancellationToken cancellationToken) =>
        YaeStyleAchievementCapture.CaptureGame(AchievementProtocolProfiles.Version38Candidate,
            Path.GetFullPath(bridgePath), Path.GetFullPath(outputPath), cancellationToken);

    public static void CaptureFixture38(string bridgePath, string outputPath, CancellationToken cancellationToken) =>
        YaeStyleAchievementCapture.CaptureFixture(Path.GetFullPath(bridgePath), Path.GetFullPath(outputPath),
            cancellationToken, AchievementProtocolProfiles.Version38Candidate);

    public static void CaptureVersion37(string bridgePath, string outputPath, CancellationToken cancellationToken) =>
        YaeStyleAchievementCapture.CaptureGame(AchievementProtocolProfiles.Version37Live,
            Path.GetFullPath(bridgePath), Path.GetFullPath(outputPath), cancellationToken);

    public static int RunSelfTest() => SyntheticTests.Run();

    public static void CaptureVersion36(
        string bridgePath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        YaeStyleAchievementCapture.CaptureGame(
            AchievementProtocolProfiles.Version36Live,
            Path.GetFullPath(bridgePath),
            Path.GetFullPath(outputPath),
            cancellationToken);
    }

    public static void CaptureFixture(
        string bridgePath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        YaeStyleAchievementCapture.CaptureFixture(
            Path.GetFullPath(bridgePath),
            Path.GetFullPath(outputPath),
            cancellationToken);
    }

    public static void CaptureFixture37(string bridgePath, string outputPath, CancellationToken cancellationToken) =>
        YaeStyleAchievementCapture.CaptureFixture(Path.GetFullPath(bridgePath), Path.GetFullPath(outputPath),
            cancellationToken, AchievementProtocolProfiles.Version37Live);
}
