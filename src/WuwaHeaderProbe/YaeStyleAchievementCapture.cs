using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WuwaHeaderProbe;

internal static partial class YaeStyleAchievementCapture
{
    private const string GameProcessName = "Client-Win64-Shipping";
    private const string GameExecutableName = "Client-Win64-Shipping.exe";
    private const long ExpectedGameImageLength = 976_121_112;
    private const string ExpectedGameImageSha256 = "0E6865A9BDB0196293D8C41D39EEBBB0DF782E31C5D2974949E7954F726D1985";
    private const string FixtureProcessName = "WuwaAchievementFixture";
    private const int WhGetMessage = 3;
    private const uint WmNull = 0;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int MaxPayloadLength = 64 * 1024 * 1024;

    private enum BridgeMessageKind : byte
    {
        Status = 1,
        Payload = 2,
        Error = 3,
        Diagnostics = 4,
        Done = 0xFF
    }

    public static void CaptureGame(
        AchievementProtocolProfile requestedProfile,
        string bridgePath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        Capture(
            requestedProfile,
            bridgePath,
            outputPath,
            GameProcessName,
            validateGameImage: true,
            pipePrefix: "WuwaAchievementPipe-",
            diagnosticsOnly: false,
            cancellationToken);
    }

    public static void DiagnoseGame(
        string bridgePath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        Capture(
            AchievementProtocolProfiles.Version36Live,
            bridgePath,
            outputPath,
            GameProcessName,
            validateGameImage: true,
            pipePrefix: "WuwaAchievementDiagPipe-",
            diagnosticsOnly: true,
            cancellationToken);
    }

    internal static void DiagnoseFixture(
        string bridgePath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        Capture(
            AchievementProtocolProfiles.Version36Live,
            bridgePath,
            outputPath,
            FixtureProcessName,
            validateGameImage: false,
            pipePrefix: "WuwaAchievementDiagPipe-",
            diagnosticsOnly: true,
            cancellationToken);
    }

    internal static void CaptureFixture(
        string bridgePath,
        string outputPath,
        CancellationToken cancellationToken,
        AchievementProtocolProfile? profile = null)
    {
        Capture(
            profile ?? AchievementProtocolProfiles.Version36Live,
            bridgePath,
            outputPath,
            FixtureProcessName,
            validateGameImage: false,
            pipePrefix: "WuwaAchievementPipe-",
            diagnosticsOnly: false,
            cancellationToken);
    }

    private static void Capture(
        AchievementProtocolProfile requestedProfile,
        string bridgePath,
        string outputPath,
        string processName,
        bool validateGameImage,
        string pipePrefix,
        bool diagnosticsOnly,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
        {
            throw new PlatformNotSupportedException("Yae 式桥接仅支持 64 位 Windows。 ");
        }

        bridgePath = Path.GetFullPath(bridgePath);
        if (!File.Exists(bridgePath))
        {
            throw new FileNotFoundException("找不到桥接 DLL。 ", bridgePath);
        }

        Console.WriteLine("等待目标进程；游戏目标请从官方启动器正常启动。 ");
        using Process process = WaitForSingleProcess(processName, TimeSpan.FromMinutes(5), cancellationToken);
        Console.WriteLine($"目标进程：{process.ProcessName}，PID {process.Id}");

        if (validateGameImage)
        {
            string imagePath = QueryImagePath(process.Id);
            bool version37 = ReferenceEquals(requestedProfile, AchievementProtocolProfiles.Version37Live);
            bool version38 = ReferenceEquals(requestedProfile, AchievementProtocolProfiles.Version38Candidate);
            LiveAchievementScanner.ValidateKnownImage(
                imagePath,
                GameExecutableName,
                version38 ? 166_892_824 : version37 ? 169_825_048 : ExpectedGameImageLength,
                version38 ? "38B3980F0436D8EAD42A0FF8C45C183936ED02CD8B4B33944A03316B68CFD887" : version37 ? "C4956C30BE531F3B992EABE42FA92FA9D10186000FE12E7546A11E1179BDAC18" : ExpectedGameImageSha256,
                version38 ? "3.8 candidate" : version37 ? "3.7 LIVE" : "3.6");
            Console.WriteLine($"已核验 {requestedProfile.Label} 游戏映像：{imagePath}");
        }

        (nint window, uint threadId) = WaitForWindowThread(
            process.Id,
            TimeSpan.FromMinutes(2),
            requireVisible: validateGameImage,
            cancellationToken);
        Console.WriteLine($"窗口线程：{threadId}；准备加载桥接 DLL。 ");

        string pipeName = $"{pipePrefix}{process.Id}";
        using var pipe = new NamedPipeServerStream(
            pipeName,
            PipeDirection.In,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);

        nint module = LoadLibraryW(bridgePath);
        if (module == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "本地加载桥接 DLL 失败");
        }

        nint hook = 0;
        try
        {
            nint hookProcedure = GetProcAddress(module, "WuwaAchievementWndHook");
            if (hookProcedure == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "桥接 DLL 缺少 WuwaAchievementWndHook 导出");
            }

            hook = SetWindowsHookExW(WhGetMessage, hookProcedure, module, threadId);
            if (hook == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "安装目标窗口消息 Hook 失败");
            }

            Console.WriteLine("消息 Hook 已安装；正在等待 DLL 内的命名管道连接。 ");
            using var connectionTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectionTimeout.CancelAfter(TimeSpan.FromSeconds(45));
            WaitForPipeAndTrigger(pipe, threadId, window, connectionTimeout.Token).GetAwaiter().GetResult();
            Console.WriteLine("桥接管道已连接；请继续登录并进入角色。 ");

            using var captureTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            captureTimeout.CancelAfter(TimeSpan.FromMinutes(5));
            ReadBridgeMessages(
                pipe,
                requestedProfile,
                Path.GetFullPath(outputPath),
                diagnosticsOnly,
                captureTimeout.Token).GetAwaiter().GetResult();
        }
        finally
        {
            if (hook != 0)
            {
                _ = UnhookWindowsHookEx(hook);
            }

            _ = FreeLibrary(module);
        }
    }

    private static async Task WaitForPipeAndTrigger(
        NamedPipeServerStream pipe,
        uint threadId,
        nint window,
        CancellationToken cancellationToken)
    {
        Task connection = pipe.WaitForConnectionAsync(cancellationToken);
        while (!connection.IsCompleted)
        {
            _ = PostThreadMessageW(threadId, WmNull, 0, 0);
            _ = PostMessageW(window, WmNull, 0, 0);
            Task delay = Task.Delay(100, cancellationToken);
            await Task.WhenAny(connection, delay).ConfigureAwait(false);
        }

        await connection.ConfigureAwait(false);
    }

    private static async Task ReadBridgeMessages(
        NamedPipeServerStream pipe,
        AchievementProtocolProfile requestedProfile,
        string outputPath,
        bool diagnosticsOnly,
        CancellationToken cancellationToken)
    {
        bool exported = false;
        while (true)
        {
            byte kindValue = (await ReadExactlyAsync(pipe, 1, cancellationToken).ConfigureAwait(false))[0];
            BridgeMessageKind kind = (BridgeMessageKind)kindValue;
            switch (kind)
            {
                case BridgeMessageKind.Status:
                    Console.WriteLine(await ReadTextAsync(pipe, cancellationToken).ConfigureAwait(false));
                    break;

                case BridgeMessageKind.Error:
                    throw new InvalidDataException(await ReadTextAsync(pipe, cancellationToken).ConfigureAwait(false));

                case BridgeMessageKind.Payload:
                {
                    byte profileId = (await ReadExactlyAsync(pipe, 1, cancellationToken).ConfigureAwait(false))[0];
                    byte[] header = await ReadExactlyAsync(pipe, 12, cancellationToken).ConfigureAwait(false);
                    int groups = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, 4));
                    int entries = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4));
                    int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
                    if (length <= 0 || length > MaxPayloadLength)
                    {
                        throw new InvalidDataException($"桥接 DLL 返回了无效 payload 长度：{length}。 ");
                    }

                    byte[] payload = await ReadExactlyAsync(pipe, length, cancellationToken).ConfigureAwait(false);
                    try
                    {
                        AchievementProtocolProfile actualProfile = profileId switch
                        {
                            35 => AchievementProtocolProfiles.Version35Live,
                            36 => AchievementProtocolProfiles.Version36Live,
                            37 => AchievementProtocolProfiles.Version37Live,
                            38 => AchievementProtocolProfiles.Version38Candidate,
                            _ => throw new InvalidDataException($"桥接 DLL 返回了未知协议版本：{profileId}。 ")
                        };
                        if (!ReferenceEquals(actualProfile, requestedProfile))
                        {
                            throw new InvalidDataException(
                                $"捕获到 {actualProfile.Label} 数据，但本次请求的是 {requestedProfile.Label}。 ");
                        }

                        AchievementInfoResponseExport response = AchievementResponseExporter.Parse(payload, actualProfile);
                        int parsedEntries = response.AchievementGroupInfoList.Sum(group => group.AchievementEntryList.Count);
                        if (response.AchievementGroupInfoList.Count != groups || parsedEntries != entries)
                        {
                            throw new InvalidDataException(
                                $"桥接统计与导出解析不一致：桥接 {groups} 组/{entries} 条，解析 {response.AchievementGroupInfoList.Count} 组/{parsedEntries} 条。 ");
                        }

                        AchievementResponseExporter.WriteFile(response, outputPath);
                        Console.WriteLine($"捕获成功：{groups} 组/{entries} 条；协议 {actualProfile.Label}");
                        Console.WriteLine($"成就 JSON：{outputPath}");
                        exported = true;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(payload);
                    }

                    break;
                }

                case BridgeMessageKind.Diagnostics:
                {
                    byte[] raw = await ReadExactlyAsync(pipe, 18 * sizeof(ulong), cancellationToken).ConfigureAwait(false);
                    ulong[] values = new ulong[18];
                    for (int index = 0; index < values.Length; index++)
                    {
                        values[index] = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(index * sizeof(ulong), sizeof(ulong)));
                    }

                    Console.WriteLine(
                        $"诊断扫描：{values[1]} 个可读写区域/{FormatBytes(values[2])}，耗时 {values[13]} ms；" +
                        $"3.6 标签 {values[6]}、合法组 {values[8]}、最大连续 {values[11]} 组/{values[12]} 条；" +
                        $"3.5 标签 {values[5]}、合法组 {values[7]}、最大连续 {values[9]} 组/{values[10]} 条。 ");
                    if (values[14] != 0)
                    {
                        Console.WriteLine(
                            $"诊断命中：协议 {values[14]}，{values[16]} 组/{values[17]} 条，payload {values[15]} 字节。 ");
                    }
                    break;
                }

                case BridgeMessageKind.Done:
                    if (!exported && !diagnosticsOnly)
                    {
                        throw new InvalidDataException("桥接会话结束，但没有收到成就 payload。 ");
                    }

                    return;

                default:
                    throw new InvalidDataException($"未知桥接消息类型：0x{kindValue:X2}。 ");
            }
        }
    }

    private static string FormatBytes(ulong bytes)
    {
        const double gibibyte = 1024d * 1024d * 1024d;
        return bytes >= (ulong)gibibyte
            ? $"{bytes / gibibyte:F2} GiB"
            : $"{bytes / (1024d * 1024d):F1} MiB";
    }

    private static async Task<string> ReadTextAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] lengthBuffer = await ReadExactlyAsync(stream, 4, cancellationToken).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(lengthBuffer);
        if (length < 0 || length > 1024 * 1024)
        {
            throw new InvalidDataException($"桥接文本长度无效：{length}。 ");
        }

        byte[] encoded = await ReadExactlyAsync(stream, length, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(encoded);
    }

    private static async Task<byte[]> ReadExactlyAsync(Stream stream, int length, CancellationToken cancellationToken)
    {
        byte[] buffer = GC.AllocateUninitializedArray<byte>(length);
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("桥接管道提前关闭。 ");
            }

            offset += read;
        }

        return buffer;
    }

    private static Process WaitForSingleProcess(
        string processName,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Process[] matches = Process.GetProcessesByName(processName);
            if (matches.Length == 1)
            {
                return matches[0];
            }

            foreach (Process match in matches)
            {
                match.Dispose();
            }

            if (matches.Length > 1)
            {
                throw new InvalidOperationException($"检测到 {matches.Length} 个 {processName} 进程，已停止以避免选错目标。 ");
            }

            Thread.Sleep(500);
        }

        throw new TimeoutException($"等待 {processName} 进程超时。 ");
    }

    private static (nint Window, uint ThreadId) WaitForWindowThread(
        int processId,
        TimeSpan timeout,
        bool requireVisible,
        CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            nint foundWindow = 0;
            uint foundThread = 0;
            EnumWindowsProc callback = (window, _) =>
            {
                uint thread = GetWindowThreadProcessId(window, out uint ownerProcessId);
                if (ownerProcessId == (uint)processId && (!requireVisible || IsWindowVisible(window)))
                {
                    foundWindow = window;
                    foundThread = thread;
                    return false;
                }

                return true;
            };
            _ = EnumWindows(callback, 0);
            GC.KeepAlive(callback);
            if (foundWindow != 0 && foundThread != 0)
            {
                return (foundWindow, foundThread);
            }

            Thread.Sleep(250);
        }

        throw new TimeoutException("等待目标主窗口超时。 ");
    }

    private static string QueryImagePath(int processId)
    {
        using SafeProcessHandle handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法核验目标进程路径");
        }

        var path = new StringBuilder(32_768);
        uint length = (uint)path.Capacity;
        if (!QueryFullProcessImageNameW(handle, 0, path, ref length))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法核验目标进程路径");
        }

        return path.ToString();
    }

    private delegate bool EnumWindowsProc(nint window, nint parameter);

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadLibraryW(string path);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetProcAddress(nint module, string name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeLibrary(nint module);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static partial nint SetWindowsHookExW(int hookId, nint procedure, nint module, uint threadId);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint threadId, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);
}
