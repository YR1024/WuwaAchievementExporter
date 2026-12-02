namespace WuwaHeaderProbe;

internal static class UdpDiagnostics
{
    private sealed class FlowStats
    {
        public int Count { get; set; }
        public long Bytes { get; set; }
        public int MinimumLength { get; set; } = int.MaxValue;
        public int MaximumLength { get; set; }
        public int KcpMatches { get; set; }
        public string FirstBytes { get; set; } = string.Empty;
    }

    public static void Print(string path, IReadOnlyCollection<ushort> ports)
    {
        var wanted = ports.ToHashSet();
        var flows = new Dictionary<string, FlowStats>();

        foreach (CapturedFrame frame in CaptureFileReader.Read(path))
        {
            if (!NetworkPacketParser.TryReadUdp(frame, out UdpPacket? udp) || udp is null ||
                (!wanted.Contains(udp.SourcePort) && !wanted.Contains(udp.DestinationPort)))
            {
                continue;
            }

            string key = $"{udp.SourceAddress}:{udp.SourcePort} → {udp.DestinationAddress}:{udp.DestinationPort}";
            if (!flows.TryGetValue(key, out FlowStats? stats))
            {
                stats = new FlowStats
                {
                    FirstBytes = Convert.ToHexString(udp.Payload.AsSpan(0, Math.Min(48, udp.Payload.Length)))
                };
                flows.Add(key, stats);
            }

            stats.Count++;
            stats.Bytes += udp.Payload.Length;
            stats.MinimumLength = Math.Min(stats.MinimumLength, udp.Payload.Length);
            stats.MaximumLength = Math.Max(stats.MaximumLength, udp.Payload.Length);
            if (KcpDatagramParser.TryParse(udp.Payload, out List<KcpSegment> segments) && segments.Count > 0)
            {
                stats.KcpMatches++;
            }
        }

        Console.WriteLine($"定向 UDP 端口：{string.Join(", ", ports)}");
        if (flows.Count == 0)
        {
            Console.WriteLine("捕获文件中没有这些端口的 UDP 包。");
            return;
        }

        foreach ((string key, FlowStats stats) in flows.OrderByDescending(p => p.Value.Count))
        {
            Console.WriteLine($"{key} | 包={stats.Count} 字节={stats.Bytes} 长度={stats.MinimumLength}..{stats.MaximumLength} KCP匹配={stats.KcpMatches}");
            Console.WriteLine($"  首包前缀={stats.FirstBytes}");
        }
    }
}
