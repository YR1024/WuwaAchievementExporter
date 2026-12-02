using System.Text;

namespace WuwaHeaderProbe;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        bool interactiveLaunch = args.Length == 0;

        try
        {
            if (interactiveLaunch)
            {
                RunInteractiveAchievementCapture();
                return 0;
            }

            if (args.Length == 1 && args[0].Equals("self-test", StringComparison.OrdinalIgnoreCase))
            {
                return SyntheticTests.Run();
            }

            if (args.Length >= 2 && args[0].Equals("analyze", StringComparison.OrdinalIgnoreCase))
            {
                bool showAll = args.Skip(2).Any(a => a.Equals("--all", StringComparison.OrdinalIgnoreCase));
                ProbeReport report = ProbeAnalyzer.Analyze(Path.GetFullPath(args[1]));
                ReportPrinter.Print(report, showAll);
                return 0;
            }

            if (args.Length >= 3 && args[0].Equals("inspect-udp", StringComparison.OrdinalIgnoreCase))
            {
                ushort[] ports = args.Skip(2).Select(ushort.Parse).ToArray();
                UdpDiagnostics.Print(Path.GetFullPath(args[1]), ports);
                return 0;
            }

            if (args.Length == 2 && args[0].Equals("trace-kcp", StringComparison.OrdinalIgnoreCase))
            {
                KcpDiagnostics.Print(Path.GetFullPath(args[1]));
                return 0;
            }

            if (args.Length >= 4 && args[0].Equals("extract", StringComparison.OrdinalIgnoreCase))
            {
                ushort[] messageIds = args.Skip(3).Select(ushort.Parse).ToArray();
                PayloadExtractor.Extract(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), messageIds);
                return 0;
            }

            if (args.Length == 7 && args[0].Equals("decrypt", StringComparison.OrdinalIgnoreCase))
            {
                PayloadDecryptor.DecryptFiles(
                    Path.GetFullPath(args[1]),
                    Path.GetFullPath(args[2]),
                    Path.GetFullPath(args[3]),
                    uint.Parse(args[4]),
                    int.Parse(args[5]),
                    Path.GetFullPath(args[6]));
                return 0;
            }

            if (args.Length == 7 && args[0].Equals("decrypt-with-ini", StringComparison.OrdinalIgnoreCase))
            {
                IniPayloadDecryptor.DecryptFiles(
                    Path.GetFullPath(args[1]),
                    Path.GetFullPath(args[2]),
                    Path.GetFullPath(args[3]),
                    uint.Parse(args[4]),
                    int.Parse(args[5]),
                    Path.GetFullPath(args[6]));
                return 0;
            }

            if (args.Length == 7 && args[0].Equals("probe-rsa-ini", StringComparison.OrdinalIgnoreCase))
            {
                RsaSessionKeyProbe.ProbeFiles(
                    Path.GetFullPath(args[1]),
                    Path.GetFullPath(args[2]),
                    Path.GetFullPath(args[3]),
                    uint.Parse(args[4]),
                    int.Parse(args[5]),
                    Path.GetFullPath(args[6]));
                return 0;
            }

            if (args.Length >= 2 && args[0].Equals("pe-imports", StringComparison.OrdinalIgnoreCase))
            {
                string[] filters = args.Skip(2).ToArray();
                PeImportInspector.Print(Path.GetFullPath(args[1]), filters);
                return 0;
            }

            if (args.Length == 3 && args[0].Equals("prepare-aes-keys", StringComparison.OrdinalIgnoreCase))
            {
                AesKeyFileBuilder.Build(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
                return 0;
            }

            if (args.Length == 3 && args[0].Equals("unwrap-pe", StringComparison.OrdinalIgnoreCase))
            {
                PeUnwrapper.Unwrap(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
                return 0;
            }

            if (args.Length >= 2 && args[0].Equals("scan-dump", StringComparison.OrdinalIgnoreCase))
            {
                MinidumpScanner.Print(
                    Path.GetFullPath(args[1]),
                    args.Skip(2).Select(Path.GetFullPath).ToArray());
                return 0;
            }

            if (args.Length == 4 && args[0].Equals("export-achievements", StringComparison.OrdinalIgnoreCase))
            {
                if (!AchievementProtocolProfiles.TryGetProfile(args[2], out AchievementProtocolProfile profile))
                {
                    throw new ArgumentException("版本必须是 3.5 或 3.6。");
                }

                AchievementResponseExporter.ExportFile(
                    Path.GetFullPath(args[1]),
                    profile,
                    Path.GetFullPath(args[3]));
                return 0;
            }

            if (args.Length == 3 && args[0].Equals("scan-live-achievements", StringComparison.OrdinalIgnoreCase))
            {
                if (!AchievementProtocolProfiles.TryGetProfile(args[1], out AchievementProtocolProfile profile))
                {
                    throw new ArgumentException("版本必须是 3.5 或 3.6。");
                }

                using var cancellation = new CancellationTokenSource();
                ConsoleCancelEventHandler handler = (_, eventArgs) =>
                {
                    eventArgs.Cancel = true;
                    cancellation.Cancel();
                };
                Console.CancelKeyPress += handler;
                try
                {
                    LiveAchievementScanner.ScanGameAndExport(
                        profile,
                        Path.GetFullPath(args[2]),
                        cancellation.Token);
                }
                finally
                {
                    Console.CancelKeyPress -= handler;
                }
                return 0;
            }

            if (args.Length == 4 && args[0].Equals("capture-achievements", StringComparison.OrdinalIgnoreCase))
            {
                if (!AchievementProtocolProfiles.TryGetProfile(args[1], out AchievementProtocolProfile profile))
                {
                    throw new ArgumentException("版本必须是 3.5 或 3.6。");
                }

                using var cancellation = new CancellationTokenSource();
                ConsoleCancelEventHandler handler = (_, eventArgs) =>
                {
                    eventArgs.Cancel = true;
                    cancellation.Cancel();
                };
                Console.CancelKeyPress += handler;
                try
                {
                    YaeStyleAchievementCapture.CaptureGame(
                        profile,
                        Path.GetFullPath(args[2]),
                        Path.GetFullPath(args[3]),
                        cancellation.Token);
                }
                finally
                {
                    Console.CancelKeyPress -= handler;
                }
                return 0;
            }

            if (args.Length is 3 or 4 && args[0].Equals("capture-fixture", StringComparison.OrdinalIgnoreCase))
            {
                AchievementProtocolProfile? fixtureProfile = null;
                if (args.Length == 4 && (!AchievementProtocolProfiles.TryGetProfile(args[3], out fixtureProfile) ||
                    fixtureProfile == AchievementProtocolProfiles.Version35Live))
                    throw new ArgumentException("Fixture 支持 3.6 / 3.7 / 3.8。");
                YaeStyleAchievementCapture.CaptureFixture(
                    Path.GetFullPath(args[1]),
                    Path.GetFullPath(args[2]),
                    CancellationToken.None,
                    fixtureProfile);
                return 0;
            }

            if (args.Length == 3 && args[0].Equals("diagnose-achievements", StringComparison.OrdinalIgnoreCase))
            {
                YaeStyleAchievementCapture.DiagnoseGame(
                    Path.GetFullPath(args[1]),
                    Path.GetFullPath(args[2]),
                    CancellationToken.None);
                return 0;
            }

            if (args.Length == 3 && args[0].Equals("diagnose-fixture", StringComparison.OrdinalIgnoreCase))
            {
                YaeStyleAchievementCapture.DiagnoseFixture(
                    Path.GetFullPath(args[1]),
                    Path.GetFullPath(args[2]),
                    CancellationToken.None);
                return 0;
            }

            if (args.Length is >= 3 and <= 5 &&
                args[0].Equals("apply-startup-hook", StringComparison.OrdinalIgnoreCase))
            {
                int timeoutSeconds = 120;
                if (args.Length >= 4)
                {
                    timeoutSeconds = int.Parse(args[3]);
                }
                string? statusPath = args.Length == 5 ? Path.GetFullPath(args[4]) : null;
                try
                {
                    ManagedStartupHookAttach.Apply(
                        int.Parse(args[1]),
                        Path.GetFullPath(args[2]),
                        TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 600)));
                    WriteAttachStatus(statusPath, $"成功：托管成就钩子已加载到 PID {args[1]}。");
                }
                catch (Exception exception)
                {
                    WriteAttachStatus(
                        statusPath,
                        $"失败：{exception.GetType().Name}: {exception.Message}");
                    throw;
                }
                return 0;
            }

            PrintUsage();
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"错误：{ex.Message}");
            if (interactiveLaunch)
            {
                PauseInteractiveWindow();
            }
            return 1;
        }
    }

    private static void RunInteractiveAchievementCapture()
    {
        Console.Title = "鸣潮成就导出（Yae 式桥接）";
        string root = AppContext.BaseDirectory;
        string bridgePath = Path.Combine(root, "WuwaAchievementBridge.dll");
        string captureRoot = Path.Combine(root, "captures");
        string outputPath = Path.Combine(
            captureRoot,
            $"{DateTime.Now:yyyyMMdd-HHmmss}-achievements-3.6.json");

        Console.WriteLine("鸣潮成就导出（Yae 式桥接）");
        Console.WriteLine("请保持本窗口打开，并通过官方启动器正常启动、登录游戏。 ");
        Console.WriteLine("捕获成功后会在 captures 文件夹生成成就 JSON。 ");
        Console.WriteLine();

        if (!File.Exists(bridgePath))
        {
            throw new FileNotFoundException("同目录中找不到 WuwaAchievementBridge.dll。 ", bridgePath);
        }

        Directory.CreateDirectory(captureRoot);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            YaeStyleAchievementCapture.CaptureGame(
                AchievementProtocolProfiles.Version36Live,
                bridgePath,
                outputPath,
                cancellation.Token);
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }

        Console.WriteLine();
        Console.WriteLine($"导出完成：{outputPath}");
        PauseInteractiveWindow();
    }

    private static void PauseInteractiveWindow()
    {
        if (Console.IsInputRedirected)
        {
            return;
        }

        Console.WriteLine();
        Console.Write("按 Enter 关闭窗口…");
        _ = Console.ReadLine();
    }

    private static void WriteAttachStatus(string? path, string message)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.AppendAllText(
            path,
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void PrintUsage()
    {
        Console.WriteLine("鸣潮成就与消息探针");
        Console.WriteLine("  直接双击 WuwaHeaderProbe.exe：启动 3.6 成就导出向导");
        Console.WriteLine("  WuwaHeaderProbe self-test");
        Console.WriteLine("  WuwaHeaderProbe analyze <pcap|pcapng> [--all]");
        Console.WriteLine("  WuwaHeaderProbe inspect-udp <pcap|pcapng> <port> [port...]");
        Console.WriteLine("  WuwaHeaderProbe trace-kcp <pcap|pcapng>");
        Console.WriteLine("  WuwaHeaderProbe extract <pcap|pcapng> <output-dir> <msg-id> [msg-id...]");
        Console.WriteLine("  WuwaHeaderProbe decrypt <rsa-key.bin> <private.pem> <cipher.bin> <seq> <expected-size> <output.bin>");
        Console.WriteLine("  WuwaHeaderProbe decrypt-with-ini <rsa-key.bin> <DefaultKuroNetwork.ini> <cipher.bin> <seq> <expected-size> <output.bin>");
        Console.WriteLine("  WuwaHeaderProbe probe-rsa-ini <rsa-key.bin> <DefaultKuroNetwork.ini> <cipher.bin> <seq> <expected-size> <output.bin>");
        Console.WriteLine("  WuwaHeaderProbe pe-imports <exe|dll> [filter...]");
        Console.WriteLine("  WuwaHeaderProbe prepare-aes-keys <keys.json> <output.txt>");
        Console.WriteLine("  WuwaHeaderProbe unwrap-pe <wrapped-file> <output.dll>");
        Console.WriteLine("  WuwaHeaderProbe scan-dump <UE4Minidump.dmp> [needle-file...]");
        Console.WriteLine("  WuwaHeaderProbe export-achievements <decompressed.bin> <3.5|3.6> <output.json>");
        Console.WriteLine("  WuwaHeaderProbe scan-live-achievements <3.5|3.6> <output.json>");
        Console.WriteLine("  WuwaHeaderProbe capture-achievements <3.5|3.6> <bridge.dll> <output.json>");
        Console.WriteLine("  WuwaHeaderProbe capture-fixture <bridge.dll> <output.json>");
        Console.WriteLine("  WuwaHeaderProbe diagnose-achievements <diagnostic-bridge.dll> <output.json>");
        Console.WriteLine("  WuwaHeaderProbe apply-startup-hook <pid> <startup-hook.dll> [timeout-seconds] [status-log]");
    }
}

internal static class ReportPrinter
{
    public static void Print(ProbeReport report, bool showAll)
    {
        Console.WriteLine($"文件：{report.SourcePath}");
        Console.WriteLine($"捕获帧：{report.CapturedFrames}；游戏 UDP：{report.GameUdpDatagrams}；有效 KCP 数据报：{report.ValidKcpDatagrams}");
        Console.WriteLine($"KCP PUSH 片段：{report.KcpPushSegments}；重组消息：{report.ReassembledKcpMessages}；有效游戏包：{report.GamePackets.Count}");
        Console.WriteLine($"数据报 CRC 失败：{report.DatagramCrcFailures}；应用包 CRC/同步丢弃字节：{report.GameStreamDiscardedBytes}");

        if (report.GameUdpDatagrams == 0)
        {
            string linkTypes = string.Join(", ", report.LinkTypes.OrderBy(p => p.Key).Select(p => $"{p.Key}:{p.Value}"));
            Console.WriteLine($"诊断：链路类型/帧数 [{linkTypes}]；可解析 UDP：{report.ParsedUdpPackets}");
            string topPairs = string.Join(", ", report.UdpPortPairs.OrderByDescending(p => p.Value).Take(16).Select(p => $"{p.Key} ({p.Value})"));
            Console.WriteLine($"主要 UDP 端口对：{topPairs}");
        }

        IEnumerable<GameHeader> packets = showAll ? report.GamePackets : report.Hits;
        foreach (GameHeader packet in packets)
        {
            string marker = packet.IsTarget ? "发现" : "消息";
            string rpc = packet.RpcId is ushort id ? $" rpc={id}" : string.Empty;
            string profile = packet.ProtocolProfile is string label ? $" profile={label}" : string.Empty;
            Console.WriteLine($"[{marker}] {packet.DirectionLabel} {packet.Name} ({packet.MessageId}) type={packet.MessageType} seq={packet.Sequence}{rpc}{profile}");
        }

        if (report.Hits.Count == 0)
        {
            Console.WriteLine("结果：未发现 3.5(19007/18549) 或 3.6 LIVE(18849/28221) 的完整成就消息头。");
        }
        else
        {
            Console.WriteLine($"结果：共发现 {report.Hits.Count} 个目标消息头；未读取或解密消息正文。");
        }
    }
}
