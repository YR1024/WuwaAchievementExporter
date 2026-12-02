using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WuwaHeaderProbe;

internal sealed record LiveAchievementScanResult(
    string ImagePath,
    int EligibleRegions,
    ulong EligibleBytes,
    ulong ReadBytes,
    int FailedReads,
    IReadOnlyDictionary<int, int> ReadErrors,
    int CandidateCount,
    int BestGroups,
    int BestEntries,
    AchievementInfoResponseExport? Response);

internal static class LiveAchievementScanner
{
    private const string GameProcessName = "Client-Win64-Shipping";
    private const string GameExecutableName = "Client-Win64-Shipping.exe";
    private const long ExpectedGameImageLength = 976_121_112;
    private const string ExpectedGameImageSha256 = "0E6865A9BDB0196293D8C41D39EEBBB0DF782E31C5D2974949E7954F726D1985";
    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessQueryInformation = 0x0400;
    private const uint MemCommit = 0x1000;
    private const uint MemPrivate = 0x20000;
    private const uint PageNoAccess = 0x01;
    private const uint PageReadWrite = 0x04;
    private const uint PageWriteCopy = 0x08;
    private const uint PageGuard = 0x100;
    private const int ScanChunkSize = 4 * 1024 * 1024;
    private const int ScanOverlap = 1024 * 1024;
    private const int ReadProbeSampleCount = 64;
    private const int ReadProbeSize = 4096;

    private sealed record MemoryRegion(ulong BaseAddress, ulong Size);
    private sealed record ReadProbeResult(
        int Samples,
        int ReadableSamples,
        IReadOnlyDictionary<int, int> Errors);

    public static void ScanGameAndExport(
        AchievementProtocolProfile profile,
        string outputPath,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
        {
            throw new PlatformNotSupportedException("只读运行时扫描仅支持 64 位 Windows。 ");
        }

        using Process process = FindSingleGameProcess();
        using SafeProcessHandle handle = OpenReadOnlyHandle(process.Id);
        string imagePath = QueryImagePath(handle);
        Console.WriteLine($"目标：{imagePath}");
        Console.WriteLine("正在核验 3.6 游戏主程序…");
        ValidateGameImagePath(imagePath);

        Console.WriteLine($"进程号：{process.Id}；权限：PROCESS_QUERY_INFORMATION | PROCESS_VM_READ");
        Console.WriteLine("范围：仅已提交的私有可写页；不注入、不写进程、不生成内存转储。 ");

        LiveAchievementScanResult result = ScanHandle(handle, imagePath, profile, cancellationToken, verbose: true);
        Console.WriteLine($"扫描：{result.EligibleRegions:N0} 个区域；读取 {result.ReadBytes:N0}/{result.EligibleBytes:N0} 字节；失败块 {result.FailedReads:N0}");
        if (result.ReadErrors.Count > 0)
        {
            Console.WriteLine($"读取失败码：{FormatReadErrors(result.ReadErrors)}");
        }

        Console.WriteLine($"候选：{result.CandidateCount:N0}；最佳候选 {result.BestGroups:N0} 组/{result.BestEntries:N0} 条");

        if (result.EligibleBytes > 0 && result.ReadBytes == 0)
        {
            throw new InvalidDataException(
                "目标进程允许枚举地址，但拒绝读取全部符合条件的页面。已停止；不会尝试启用调试权限或绕过反作弊。 ");
        }

        if (result.Response is null)
        {
            throw new InvalidDataException("没有在当前私有可写内存中找到完整成就列表。请确认已进入角色并等待登录数据加载完成。 ");
        }

        AchievementResponseExporter.WriteFile(result.Response, outputPath);
        Console.WriteLine($"成就 JSON：{outputPath}");
    }

    internal static LiveAchievementScanResult ScanCurrentProcessForTest(
        AchievementProtocolProfile profile,
        CancellationToken cancellationToken)
    {
        using SafeProcessHandle handle = OpenReadOnlyHandle(Environment.ProcessId);
        return ScanHandle(handle, "<self-test>", profile, cancellationToken, verbose: false);
    }

    private static Process FindSingleGameProcess()
    {
        Process[] matches = Process.GetProcessesByName(GameProcessName);
        if (matches.Length == 0)
        {
            throw new InvalidOperationException("没有检测到鸣潮游戏进程。请先通过官方启动器进入角色。 ");
        }

        if (matches.Length != 1)
        {
            foreach (Process match in matches) match.Dispose();
            throw new InvalidOperationException($"检测到 {matches.Length} 个同名游戏进程，已停止以避免选错目标。 ");
        }

        return matches[0];
    }

    private static SafeProcessHandle OpenReadOnlyHandle(int processId)
    {
        SafeProcessHandle handle = OpenProcess(ProcessQueryInformation | ProcessVmRead, false, processId);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "无法以只读权限打开目标进程");
        }

        return handle;
    }

    private static string QueryImagePath(SafeProcessHandle handle)
    {
        var path = new StringBuilder(32_768);
        uint length = (uint)path.Capacity;
        if (!QueryFullProcessImageNameW(handle, 0, path, ref length))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法核验目标进程路径");
        }

        return path.ToString();
    }

    private static string FormatReadErrors(IReadOnlyDictionary<int, int> errors)
    {
        return string.Join(
            "；",
            errors
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key)
                .Select(pair =>
                {
                    string message = pair.Key == 0
                        ? "调用未返回数据"
                        : new Win32Exception(pair.Key).Message;
                    return $"{pair.Key} ({message}) × {pair.Value:N0}";
                }));
    }

    internal static string QueryCurrentProcessImagePathForTest()
    {
        using SafeProcessHandle handle = OpenReadOnlyHandle(Environment.ProcessId);
        return QueryImagePath(handle);
    }

    internal static bool ValidateReadFailureDiagnosticsForTest()
    {
        using SafeProcessHandle handle = OpenReadOnlyHandle(Environment.ProcessId);
        ReadProbeResult result = ProbeReadableRegions(
            handle,
            new[] { new MemoryRegion(1, ReadProbeSize) },
            CancellationToken.None);
        return result.Samples == 1 &&
            result.ReadableSamples == 0 &&
            result.Errors.Values.Sum() == 1 &&
            result.Errors.Keys.All(error => error != 0);
    }

    private static void ValidateGameImagePath(string imagePath)
    {
        ValidateKnownImage(
            imagePath,
            GameExecutableName,
            ExpectedGameImageLength,
            ExpectedGameImageSha256);
    }

    internal static void ValidateKnownImage(
        string imagePath,
        string expectedFileName,
        long expectedLength,
        string expectedSha256,
        string version = "3.6")
    {
        if (!Path.GetFileName(imagePath).Equals(expectedFileName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"同名进程的程序文件名不是 {expectedFileName}，已停止。实际路径：{imagePath}");
        }

        var image = new FileInfo(imagePath);
        if (!image.Exists || image.Length != expectedLength)
        {
            throw new InvalidOperationException($"游戏主程序大小与 {version} 配置不一致，已停止。实际路径：{imagePath}");
        }

        using FileStream stream = image.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        string actualSha256 = Convert.ToHexString(SHA256.HashData(stream));
        if (!actualSha256.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"游戏主程序 SHA-256 与 {version} 配置不一致，已停止。实际路径：{imagePath}");
        }
    }

    private static LiveAchievementScanResult ScanHandle(
        SafeProcessHandle handle,
        string imagePath,
        AchievementProtocolProfile profile,
        CancellationToken cancellationToken,
        bool verbose)
    {
        IReadOnlyList<MemoryRegion> regions = EnumerateEligibleRegions(handle);
        ulong eligibleBytes = regions.Aggregate(0UL, (sum, region) => checked(sum + region.Size));
        if (verbose)
        {
            Console.WriteLine($"可扫描私有可写内存：{regions.Count:N0} 个区域，{eligibleBytes / 1024.0 / 1024 / 1024:F2} GB");
        }

        ReadProbeResult readProbe = ProbeReadableRegions(handle, regions, cancellationToken);
        if (verbose && readProbe.Samples > 0)
        {
            Console.WriteLine($"只读预检：分散抽样 {readProbe.Samples:N0} 个区域，可读 {readProbe.ReadableSamples:N0} 个");
        }

        if (readProbe.Samples > 0 && readProbe.ReadableSamples == 0)
        {
            return new LiveAchievementScanResult(
                imagePath,
                regions.Count,
                eligibleBytes,
                0,
                readProbe.Samples,
                readProbe.Errors,
                0,
                0,
                0,
                null);
        }

        byte[] readBuffer = GC.AllocateUninitializedArray<byte>(ScanChunkSize);
        byte[] scanBuffer = GC.AllocateUninitializedArray<byte>(ScanChunkSize + ScanOverlap);
        var seenAddresses = new HashSet<ulong>();
        AchievementInfoResponseExport? bestResponse = null;
        int bestGroups = 0;
        int bestEntries = 0;
        int bestLength = 0;
        int candidateCount = 0;
        int failedReads = 0;
        var readErrors = new Dictionary<int, int>();
        ulong readBytes = 0;
        ulong processedBytes = 0;
        ulong nextProgress = 512UL * 1024 * 1024;

        try
        {
            foreach (MemoryRegion region in regions)
            {
                ulong consumed = 0;
                int carry = 0;
                while (consumed < region.Size)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int requested = checked((int)Math.Min((ulong)ScanChunkSize, region.Size - consumed));
                    ulong address = checked(region.BaseAddress + consumed);
                    bool readSucceeded = ReadProcessMemory(
                        handle,
                        new IntPtr(checked((long)address)),
                        readBuffer,
                        (nuint)requested,
                        out nuint bytesReadValue);
                    int readError = readSucceeded ? 0 : Marshal.GetLastWin32Error();

                    int bytesRead = bytesReadValue > int.MaxValue ? 0 : (int)bytesReadValue;
                    if (!readSucceeded)
                    {
                        failedReads++;
                        readErrors[readError] = readErrors.GetValueOrDefault(readError) + 1;
                    }

                    if (bytesRead == 0)
                    {
                        if (readSucceeded)
                        {
                            failedReads++;
                            readErrors[0] = readErrors.GetValueOrDefault(0) + 1;
                        }

                        carry = 0;
                    }
                    else
                    {
                        Buffer.BlockCopy(readBuffer, 0, scanBuffer, carry, bytesRead);
                        int validLength = carry + bytesRead;
                        ulong chunkBase = address - (ulong)carry;
                        ReadOnlySpan<byte> chunk = scanBuffer.AsSpan(0, validLength);

                        foreach (AchievementProtobufSlice candidate in AchievementProtobufCarver.FindCandidates(chunk, profile))
                        {
                            ulong candidateAddress = checked(chunkBase + (ulong)candidate.Offset);
                            if (!seenAddresses.Add(candidateAddress)) continue;

                            AchievementInfoResponseExport parsed;
                            try
                            {
                                parsed = AchievementResponseExporter.Parse(
                                    chunk.Slice(candidate.Offset, candidate.Length),
                                    profile);
                            }
                            catch (InvalidDataException)
                            {
                                continue;
                            }

                            candidateCount++;
                            bool isBetter = candidate.Entries > bestEntries ||
                                (candidate.Entries == bestEntries && candidate.Groups > bestGroups) ||
                                (candidate.Entries == bestEntries && candidate.Groups == bestGroups && candidate.Length > bestLength);
                            if (isBetter)
                            {
                                bestResponse = parsed;
                                bestGroups = candidate.Groups;
                                bestEntries = candidate.Entries;
                                bestLength = candidate.Length;
                            }
                        }

                        int nextCarry = Math.Min(ScanOverlap, validLength);
                        Buffer.BlockCopy(scanBuffer, validLength - nextCarry, scanBuffer, 0, nextCarry);
                        carry = nextCarry;
                        readBytes += (ulong)bytesRead;
                    }

                    consumed += (ulong)requested;
                    processedBytes += (ulong)requested;
                    if (verbose && processedBytes >= nextProgress)
                    {
                        double percent = eligibleBytes == 0 ? 100 : processedBytes * 100.0 / eligibleBytes;
                        Console.WriteLine($"扫描进度：{percent:F1}%（已读取 {readBytes / 1024.0 / 1024 / 1024:F2} GB）");
                        nextProgress += 512UL * 1024 * 1024;
                    }
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(readBuffer);
            CryptographicOperations.ZeroMemory(scanBuffer);
        }

        return new LiveAchievementScanResult(
            imagePath,
            regions.Count,
            eligibleBytes,
            readBytes,
            failedReads,
            readErrors,
            candidateCount,
            bestGroups,
            bestEntries,
            bestResponse);
    }

    private static ReadProbeResult ProbeReadableRegions(
        SafeProcessHandle handle,
        IReadOnlyList<MemoryRegion> regions,
        CancellationToken cancellationToken)
    {
        int sampleCount = Math.Min(ReadProbeSampleCount, regions.Count);
        if (sampleCount == 0)
        {
            return new ReadProbeResult(0, 0, new Dictionary<int, int>());
        }

        byte[] probeBuffer = GC.AllocateUninitializedArray<byte>(ReadProbeSize);
        int readableSamples = 0;
        var errors = new Dictionary<int, int>();

        try
        {
            for (int sample = 0; sample < sampleCount; sample++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int regionIndex = sampleCount == 1
                    ? 0
                    : checked((int)((long)sample * (regions.Count - 1) / (sampleCount - 1)));
                MemoryRegion region = regions[regionIndex];
                int requested = checked((int)Math.Min((ulong)ReadProbeSize, region.Size));
                bool readSucceeded = ReadProcessMemory(
                    handle,
                    new IntPtr(checked((long)region.BaseAddress)),
                    probeBuffer,
                    (nuint)requested,
                    out nuint bytesRead);
                int readError = readSucceeded ? 0 : Marshal.GetLastWin32Error();

                if (bytesRead > 0)
                {
                    readableSamples++;
                }
                else
                {
                    errors[readError] = errors.GetValueOrDefault(readError) + 1;
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(probeBuffer);
        }

        return new ReadProbeResult(sampleCount, readableSamples, errors);
    }

    private static IReadOnlyList<MemoryRegion> EnumerateEligibleRegions(SafeProcessHandle handle)
    {
        var regions = new List<MemoryRegion>();
        ulong address = 0;
        nuint structureSize = (nuint)Marshal.SizeOf<MemoryBasicInformation>();

        while (true)
        {
            nuint result = VirtualQueryEx(
                handle,
                new IntPtr(checked((long)address)),
                out MemoryBasicInformation information,
                structureSize);
            if (result == 0) break;

            ulong baseAddress = unchecked((ulong)information.BaseAddress.ToInt64());
            ulong regionSize = (ulong)information.RegionSize;
            if (regionSize == 0) break;

            uint baseProtection = information.Protect & 0xFF;
            bool eligible = information.State == MemCommit &&
                information.Type == MemPrivate &&
                (information.Protect & (PageGuard | PageNoAccess)) == 0 &&
                baseProtection is PageReadWrite or PageWriteCopy;
            if (eligible)
            {
                regions.Add(new MemoryRegion(baseAddress, regionSize));
            }

            ulong nextAddress = baseAddress + regionSize;
            if (nextAddress <= address || nextAddress > long.MaxValue) break;
            address = nextAddress;
        }

        return regions;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport(
        "kernel32.dll",
        EntryPoint = "QueryFullProcessImageNameW",
        CharSet = CharSet.Unicode,
        ExactSpelling = true,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(
        SafeProcessHandle process,
        uint flags,
        StringBuilder executableName,
        ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQueryEx(
        SafeProcessHandle process,
        IntPtr address,
        out MemoryBasicInformation buffer,
        nuint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(
        SafeProcessHandle process,
        IntPtr baseAddress,
        [Out] byte[] buffer,
        nuint size,
        out nuint numberOfBytesRead);
}
