namespace WuwaHeaderProbe;

internal static class KcpDiagnostics
{
    private sealed record Observation(int FrameIndex, TrafficDirection Direction, uint Conversation, uint Sequence, byte Fragment, int Length);

    private sealed record StreamInfo(
        TrafficDirection Direction,
        string Client,
        string Server,
        uint Conversation,
        SortedDictionary<uint, KcpSegment> Segments);

    public static void Print(string path)
    {
        var streams = new Dictionary<string, StreamInfo>();
        var observations = new List<Observation>();
        int frameIndex = 0;

        foreach (CapturedFrame frame in CaptureFileReader.Read(path))
        {
            frameIndex++;
            if (!NetworkPacketParser.TryReadUdp(frame, out UdpPacket? udp) || udp is null ||
                udp.Payload.Length is 1 or 13 ||
                !KcpDatagramParser.TryParse(udp.Payload, out List<KcpSegment> segments) ||
                segments.Count == 0)
            {
                continue;
            }

            bool fromKnownServerPort = ProbeAnalyzer.IsGameServerPort(udp.SourcePort);
            bool toKnownServerPort = ProbeAnalyzer.IsGameServerPort(udp.DestinationPort);
            TrafficDirection? inferred = ProbeAnalyzer.InferDirection(udp, fromKnownServerPort, toKnownServerPort);
            if (inferred is null)
            {
                continue;
            }

            TrafficDirection direction = inferred.Value;
            string client = direction == TrafficDirection.ClientToServer
                ? $"{udp.SourceAddress}:{udp.SourcePort}"
                : $"{udp.DestinationAddress}:{udp.DestinationPort}";
            string server = direction == TrafficDirection.ClientToServer
                ? $"{udp.DestinationAddress}:{udp.DestinationPort}"
                : $"{udp.SourceAddress}:{udp.SourcePort}";

            foreach (KcpSegment segment in segments)
            {
                observations.Add(new Observation(frameIndex, direction, segment.Conversation, segment.Sequence, segment.Fragment, segment.Data.Length));
                string key = $"{client}|{server}|{segment.Conversation}|{direction}";
                if (!streams.TryGetValue(key, out StreamInfo? stream))
                {
                    stream = new StreamInfo(direction, client, server, segment.Conversation, []);
                    streams.Add(key, stream);
                }

                stream.Segments.TryAdd(segment.Sequence, segment);
            }
        }

        Console.WriteLine($"文件：{path}");
        Console.WriteLine("按捕获顺序最早的 KCP PUSH：");
        foreach (Observation observation in observations.Take(24))
        {
            string direction = observation.Direction == TrafficDirection.ClientToServer ? "C→S" : "S→C";
            Console.WriteLine($"  frame={observation.FrameIndex} {direction} conv={observation.Conversation} sn={observation.Sequence} frag={observation.Fragment} bytes={observation.Length}");
        }

        foreach (StreamInfo stream in streams.Values.OrderBy(s => s.Direction).ThenBy(s => s.Conversation))
        {
            KcpSegment[] segments = stream.Segments.Values.ToArray();
            string direction = stream.Direction == TrafficDirection.ClientToServer ? "客户端→服务器" : "服务器→客户端";
            Console.WriteLine($"流：{direction} conv={stream.Conversation} {stream.Client} ↔ {stream.Server} 片段={segments.Length}");
            if (segments.Length == 0)
            {
                continue;
            }

            List<string> gaps = [];
            for (int i = 1; i < segments.Length; i++)
            {
                if (segments[i].Sequence != segments[i - 1].Sequence + 1)
                {
                    gaps.Add($"{segments[i - 1].Sequence}→{segments[i].Sequence}");
                }
            }

            Console.WriteLine($"  KCP sn={segments[0].Sequence}..{segments[^1].Sequence}；缺口={(gaps.Count == 0 ? "无" : string.Join(",", gaps))}");
            foreach ((uint start, uint end, int fragmentCount, byte[] data) in Reassemble(segments))
            {
                string prefix = Convert.ToHexString(data.AsSpan(0, Math.Min(32, data.Length)));
                Console.WriteLine($"  消息 sn={start}..{end} 片段={fragmentCount} 字节={data.Length} 前缀={prefix}");
            }
        }
    }

    private static IEnumerable<(uint Start, uint End, int FragmentCount, byte[] Data)> Reassemble(KcpSegment[] segments)
    {
        int index = 0;
        while (index < segments.Length)
        {
            int startIndex = index;
            byte expectedFragment = segments[index].Fragment;
            using var output = new MemoryStream();
            uint priorSequence = segments[index].Sequence;
            bool complete = false;
            int fragmentCount = 0;

            for (int cursor = index; cursor < segments.Length; cursor++)
            {
                KcpSegment segment = segments[cursor];
                if ((cursor > index && segment.Sequence != priorSequence + 1) || segment.Fragment != expectedFragment)
                {
                    break;
                }

                output.Write(segment.Data);
                fragmentCount++;
                priorSequence = segment.Sequence;
                if (expectedFragment == 0)
                {
                    complete = true;
                    index = cursor + 1;
                    break;
                }

                expectedFragment--;
            }

            if (complete)
            {
                yield return (segments[startIndex].Sequence, priorSequence, fragmentCount, output.ToArray());
            }
            else
            {
                string prefix = Convert.ToHexString(segments[startIndex].Data.AsSpan(0, Math.Min(32, segments[startIndex].Data.Length)));
                Console.WriteLine($"  未完成 sn={segments[startIndex].Sequence} frag={segments[startIndex].Fragment} 字节={segments[startIndex].Data.Length} 前缀={prefix}");
                index = startIndex + 1;
            }
        }
    }
}
