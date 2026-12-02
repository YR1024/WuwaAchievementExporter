using System.Buffers.Binary;
using System.Net;

namespace WuwaHeaderProbe;

internal enum TrafficDirection
{
    ClientToServer,
    ServerToClient
}

internal sealed record UdpPacket(string SourceAddress, ushort SourcePort, string DestinationAddress, ushort DestinationPort, byte[] Payload);

internal sealed record KcpSegment(uint Conversation, byte Fragment, uint Sequence, byte[] Data);

internal sealed record GameHeader(
    TrafficDirection Direction,
    byte MessageType,
    uint Sequence,
    ushort? RpcId,
    ushort MessageId,
    uint PayloadCrc,
    byte[] ExtendedHeader,
    byte[] RawPayload)
{
    private bool HasAchievementInfo(out AchievementMessageInfo info) =>
        AchievementProtocolProfiles.TryGetMessage(MessageId, out info);

    public bool IsTarget => HasAchievementInfo(out AchievementMessageInfo info) && info.IsTarget;
    public string DirectionLabel => Direction == TrafficDirection.ClientToServer ? "客户端→服务器" : "服务器→客户端";
    public string Name => HasAchievementInfo(out AchievementMessageInfo info) ? info.Name : "Unknown";
    public string? ProtocolProfile => HasAchievementInfo(out AchievementMessageInfo info) ? info.DisplayLabel : null;
}

internal sealed class ProbeReport
{
    public required string SourcePath { get; init; }
    public int CapturedFrames { get; set; }
    public int GameUdpDatagrams { get; set; }
    public int ValidKcpDatagrams { get; set; }
    public int DatagramCrcFailures { get; set; }
    public int KcpPushSegments { get; set; }
    public int ReassembledKcpMessages { get; set; }
    public int GameStreamDiscardedBytes { get; set; }
    public int ParsedUdpPackets { get; set; }
    public Dictionary<int, int> LinkTypes { get; } = [];
    public Dictionary<string, int> UdpPortPairs { get; } = [];
    public List<GameHeader> GamePackets { get; } = [];
    public List<GameHeader> Hits => GamePackets.Where(p => p.IsTarget).ToList();
}

internal static class ProbeAnalyzer
{
    public static ProbeReport Analyze(string path)
    {
        var report = new ProbeReport { SourcePath = path };
        var streams = new Dictionary<string, SegmentCollector>();
        var streamDirections = new Dictionary<string, TrafficDirection>();

        foreach (CapturedFrame frame in CaptureFileReader.Read(path))
        {
            report.CapturedFrames++;
            Increment(report.LinkTypes, frame.LinkType);
            if (!NetworkPacketParser.TryReadUdp(frame, out UdpPacket? udp) || udp is null)
            {
                continue;
            }

            report.ParsedUdpPackets++;
            Increment(report.UdpPortPairs, $"{udp.SourcePort}→{udp.DestinationPort}");

            if (udp.Payload.Length is 1 or 13)
            {
                continue;
            }

            if (!KcpDatagramParser.TryParse(udp.Payload, out List<KcpSegment> segments))
            {
                continue;
            }

            if (segments.Count == 0)
            {
                continue;
            }

            bool fromKnownServerPort = IsGameServerPort(udp.SourcePort);
            bool toKnownServerPort = IsGameServerPort(udp.DestinationPort);
            TrafficDirection? inferredDirection = InferDirection(udp, fromKnownServerPort, toKnownServerPort);
            if (inferredDirection is null)
            {
                continue;
            }

            report.GameUdpDatagrams++;
            report.ValidKcpDatagrams++;
            TrafficDirection direction = inferredDirection.Value;
            string client = direction == TrafficDirection.ClientToServer
                ? $"{udp.SourceAddress}:{udp.SourcePort}"
                : $"{udp.DestinationAddress}:{udp.DestinationPort}";
            string server = direction == TrafficDirection.ClientToServer
                ? $"{udp.DestinationAddress}:{udp.DestinationPort}"
                : $"{udp.SourceAddress}:{udp.SourcePort}";

            foreach (KcpSegment segment in segments)
            {
                report.KcpPushSegments++;
                string key = $"{client}|{server}|{segment.Conversation}|{direction}";
                if (!streams.TryGetValue(key, out SegmentCollector? collector))
                {
                    collector = new SegmentCollector();
                    streams.Add(key, collector);
                    streamDirections.Add(key, direction);
                }

                collector.Add(segment);
            }
        }

        foreach ((string key, SegmentCollector collector) in streams)
        {
            var gameStream = new GameStreamParser(streamDirections[key]);
            foreach (byte[] kcpMessage in collector.Reassemble())
            {
                report.ReassembledKcpMessages++;
                gameStream.Append(kcpMessage, report.GamePackets);
            }

            report.GameStreamDiscardedBytes += gameStream.DiscardedBytes;
        }

        return report;
    }

    internal static bool IsGameServerPort(ushort port) =>
        port is >= 13100 and <= 13200 or >= 23100 and <= 23200;

    internal static TrafficDirection? InferDirection(UdpPacket udp, bool fromKnownServerPort, bool toKnownServerPort)
    {
        if (fromKnownServerPort != toKnownServerPort)
        {
            return fromKnownServerPort ? TrafficDirection.ServerToClient : TrafficDirection.ClientToServer;
        }

        bool sourceLocal = IsLocalAddress(udp.SourceAddress);
        bool destinationLocal = IsLocalAddress(udp.DestinationAddress);
        if (sourceLocal == destinationLocal)
        {
            return null;
        }

        return sourceLocal ? TrafficDirection.ClientToServer : TrafficDirection.ServerToClient;
    }

    private static bool IsLocalAddress(string value)
    {
        if (!IPAddress.TryParse(value, out IPAddress? address))
        {
            return false;
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            byte[] bytes = address.GetAddressBytes();
            return bytes[0] == 10 ||
                   (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 169 && bytes[1] == 254);
        }

        byte first = address.GetAddressBytes()[0];
        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || (first & 0xFE) == 0xFC;
    }

    private static void Increment<TKey>(Dictionary<TKey, int> values, TKey key) where TKey : notnull
    {
        values[key] = values.GetValueOrDefault(key) + 1;
    }
}

internal static class NetworkPacketParser
{
    public static bool TryReadUdp(CapturedFrame frame, out UdpPacket? packet)
    {
        packet = null;
        ReadOnlySpan<byte> data = frame.Data;
        int ipOffset;
        ushort etherType;

        switch (frame.LinkType)
        {
            case 1 when data.Length >= 14:
                ipOffset = 14;
                etherType = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(12, 2));
                while (etherType is 0x8100 or 0x88A8 or 0x9100)
                {
                    if (data.Length < ipOffset + 4)
                    {
                        return false;
                    }

                    etherType = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(ipOffset + 2, 2));
                    ipOffset += 4;
                }
                break;
            case 101:
                ipOffset = 0;
                etherType = data.Length > 0 && (data[0] >> 4) == 6 ? (ushort)0x86DD : (ushort)0x0800;
                break;
            case 113 when data.Length >= 16:
                ipOffset = 16;
                etherType = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(14, 2));
                break;
            case 276 when data.Length >= 20:
                ipOffset = 20;
                etherType = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(0, 2));
                break;
            default:
                return false;
        }

        return etherType switch
        {
            0x0800 => TryReadIpv4Udp(data, ipOffset, out packet),
            0x86DD => TryReadIpv6Udp(data, ipOffset, out packet),
            _ => false
        };
    }

    private static bool TryReadIpv4Udp(ReadOnlySpan<byte> data, int offset, out UdpPacket? packet)
    {
        packet = null;
        if (data.Length < offset + 20 || (data[offset] >> 4) != 4)
        {
            return false;
        }

        int headerLength = (data[offset] & 0x0F) * 4;
        if (headerLength < 20 || data.Length < offset + headerLength + 8 || data[offset + 9] != 17)
        {
            return false;
        }

        ushort fragment = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 6, 2));
        if ((fragment & 0x1FFF) != 0)
        {
            return false;
        }

        string source = new IPAddress(data.Slice(offset + 12, 4)).ToString();
        string destination = new IPAddress(data.Slice(offset + 16, 4)).ToString();
        return TryReadUdp(data, offset + headerLength, source, destination, out packet);
    }

    private static bool TryReadIpv6Udp(ReadOnlySpan<byte> data, int offset, out UdpPacket? packet)
    {
        packet = null;
        if (data.Length < offset + 40 || (data[offset] >> 4) != 6)
        {
            return false;
        }

        string source = new IPAddress(data.Slice(offset + 8, 16)).ToString();
        string destination = new IPAddress(data.Slice(offset + 24, 16)).ToString();
        byte nextHeader = data[offset + 6];
        int cursor = offset + 40;

        while (nextHeader != 17)
        {
            if (nextHeader is 0 or 43 or 60)
            {
                if (data.Length < cursor + 2)
                {
                    return false;
                }

                byte following = data[cursor];
                int length = (data[cursor + 1] + 1) * 8;
                if (data.Length < cursor + length)
                {
                    return false;
                }

                nextHeader = following;
                cursor += length;
            }
            else if (nextHeader == 44)
            {
                if (data.Length < cursor + 8 || (BinaryPrimitives.ReadUInt16BigEndian(data.Slice(cursor + 2, 2)) & 0xFFF8) != 0)
                {
                    return false;
                }

                nextHeader = data[cursor];
                cursor += 8;
            }
            else if (nextHeader == 51)
            {
                if (data.Length < cursor + 2)
                {
                    return false;
                }

                byte following = data[cursor];
                int length = (data[cursor + 1] + 2) * 4;
                if (data.Length < cursor + length)
                {
                    return false;
                }

                nextHeader = following;
                cursor += length;
            }
            else
            {
                return false;
            }
        }

        return TryReadUdp(data, cursor, source, destination, out packet);
    }

    private static bool TryReadUdp(ReadOnlySpan<byte> data, int offset, string source, string destination, out UdpPacket? packet)
    {
        packet = null;
        if (data.Length < offset + 8)
        {
            return false;
        }

        ushort sourcePort = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
        ushort destinationPort = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 2, 2));
        ushort udpLength = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 4, 2));
        if (udpLength < 8 || data.Length < offset + udpLength)
        {
            return false;
        }

        packet = new UdpPacket(source, sourcePort, destination, destinationPort, data.Slice(offset + 8, udpLength - 8).ToArray());
        return true;
    }
}

internal static class KcpDatagramParser
{
    private const byte PushCommand = 81;

    public static bool TryParse(byte[] datagram, out List<KcpSegment> segments)
    {
        segments = [];
        if (datagram.Length < 28)
        {
            return false;
        }

        uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(datagram.AsSpan(datagram.Length - 4, 4));
        uint actualCrc = Crc32.Compute(datagram.AsSpan(0, datagram.Length - 4));
        if (expectedCrc != actualCrc)
        {
            return false;
        }

        var parsed = new List<KcpSegment>();
        int offset = 0;
        int end = datagram.Length - 4;
        while (offset < end)
        {
            if (end - offset < 24)
            {
                return false;
            }

            uint conversation = BinaryPrimitives.ReadUInt32LittleEndian(datagram.AsSpan(offset, 4));
            byte command = datagram[offset + 4];
            byte fragment = datagram[offset + 5];
            uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(datagram.AsSpan(offset + 12, 4));
            uint lengthValue = BinaryPrimitives.ReadUInt32LittleEndian(datagram.AsSpan(offset + 20, 4));
            if (lengthValue > int.MaxValue || lengthValue > end - offset - 24)
            {
                return false;
            }

            int length = (int)lengthValue;
            if (command == PushCommand)
            {
                parsed.Add(new KcpSegment(conversation, fragment, sequence, datagram.AsSpan(offset + 24, length).ToArray()));
            }

            offset += 24 + length;
        }

        segments = parsed;
        return true;
    }
}

internal sealed class SegmentCollector
{
    private readonly SortedDictionary<uint, KcpSegment> _segments = [];

    public void Add(KcpSegment segment)
    {
        _segments.TryAdd(segment.Sequence, segment);
    }

    public IEnumerable<byte[]> Reassemble()
    {
        KcpSegment[] segments = _segments.Values.ToArray();
        int index = 0;
        while (index < segments.Length)
        {
            int start = index;
            byte expectedFragment = segments[index].Fragment;
            using var output = new MemoryStream();
            uint priorSequence = segments[index].Sequence;
            bool complete = false;

            for (int cursor = index; cursor < segments.Length; cursor++)
            {
                KcpSegment segment = segments[cursor];
                if (cursor > index && segment.Sequence != priorSequence + 1)
                {
                    break;
                }

                if (segment.Fragment != expectedFragment)
                {
                    break;
                }

                output.Write(segment.Data);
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
                yield return output.ToArray();
            }
            else
            {
                index = start + 1;
            }
        }
    }
}

internal sealed class GameStreamParser(TrafficDirection direction)
{
    private const int MaxPacketSize = 16 * 1024 * 1024;
    private static readonly HashSet<byte> ValidTypes = [1, 2, 4, 17, 18, 20];
    private readonly List<byte> _buffer = [];

    public int DiscardedBytes { get; private set; }

    public void Append(byte[] data, List<GameHeader> output)
    {
        _buffer.AddRange(data);
        Parse(output);
    }

    private void Parse(List<GameHeader> output)
    {
        while (_buffer.Count >= 4)
        {
            if (TryParseAt(0, out GameHeader? packet, out int size, requireComplete: false))
            {
                output.Add(packet!);
                _buffer.RemoveRange(0, size);
                continue;
            }

            int fullFrameOffset = FindCompleteFrameOffset();
            if (fullFrameOffset > 0)
            {
                _buffer.RemoveRange(0, fullFrameOffset);
                DiscardedBytes += fullFrameOffset;
                continue;
            }

            if (LooksLikeIncompleteFrameAtStart())
            {
                return;
            }

            _buffer.RemoveAt(0);
            DiscardedBytes++;
        }
    }

    private int FindCompleteFrameOffset()
    {
        int searchLimit = Math.Min(_buffer.Count - 4, 256 * 1024);
        for (int offset = 1; offset <= searchLimit; offset++)
        {
            if (TryParseAt(offset, out _, out _, requireComplete: true))
            {
                return offset;
            }
        }

        return -1;
    }

    private bool LooksLikeIncompleteFrameAtStart()
    {
        if (_buffer.Count < 4 || !ValidTypes.Contains(_buffer[3]))
        {
            return false;
        }

        int size = ReadU24(_buffer, 0) + 3;
        int minimum = MinimumSize(_buffer[3]);
        return size >= minimum && size <= MaxPacketSize && _buffer.Count < size;
    }

    private bool TryParseAt(int offset, out GameHeader? packet, out int packetSize, bool requireComplete)
    {
        packet = null;
        packetSize = 0;
        if (_buffer.Count < offset + 4)
        {
            return false;
        }

        byte messageType = _buffer[offset + 3];
        if (!ValidTypes.Contains(messageType))
        {
            return false;
        }

        int size = ReadU24(_buffer, offset) + 3;
        int minimum = MinimumSize(messageType);
        if (size < minimum || size > MaxPacketSize)
        {
            return false;
        }

        if (_buffer.Count < offset + size)
        {
            return false;
        }

        int cursor = offset + 4;
        uint sequence = ReadU32(_buffer, cursor);
        cursor += 4;
        bool push = messageType is 4 or 20;
        ushort? rpcId = null;
        if (!push)
        {
            ushort value = ReadU16(_buffer, cursor);
            rpcId = value == 0 ? null : value;
            cursor += 2;
        }

        ushort messageId = ReadU16(_buffer, cursor);
        cursor += 2;
        uint expectedCrc = ReadU32(_buffer, cursor);
        cursor += 4;
        if (messageType is 17 or 18 or 20)
        {
            cursor += 4;
        }

        int payloadLength = offset + size - cursor;
        if (payloadLength < 0)
        {
            return false;
        }

        byte[] bytes = _buffer.ToArray();
        uint actualCrc = Crc32.Compute(bytes.AsSpan(cursor, payloadLength));
        if (actualCrc != expectedCrc)
        {
            return false;
        }

        packetSize = size;
        byte[] extendedHeader = messageType is 17 or 18 or 20
            ? bytes.AsSpan(cursor - 4, 4).ToArray()
            : [];
        byte[] rawPayload = bytes.AsSpan(cursor, payloadLength).ToArray();
        packet = new GameHeader(direction, messageType, sequence, rpcId, messageId, expectedCrc, extendedHeader, rawPayload);
        return true;
    }

    private static int MinimumSize(byte type)
    {
        bool push = type is 4 or 20;
        bool extended = type is 17 or 18 or 20;
        return 3 + 1 + 4 + (push ? 0 : 2) + 2 + 4 + (extended ? 4 : 0);
    }

    private static int ReadU24(List<byte> data, int offset) =>
        data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16);

    private static ushort ReadU16(List<byte> data, int offset) =>
        (ushort)(data[offset] | (data[offset + 1] << 8));

    private static uint ReadU32(List<byte> data, int offset) =>
        (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));
}

internal static class Crc32
{
    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
            }
        }

        return ~crc;
    }
}
