using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WuwaHeaderProbe;

internal static class PayloadExtractor
{
    public static void Extract(string capturePath, string outputDirectory, IReadOnlyCollection<ushort> messageIds)
    {
        Directory.CreateDirectory(outputDirectory);
        ProbeReport report = ProbeAnalyzer.Analyze(capturePath);
        GameHeader[] selected = report.GamePackets.Where(packet => messageIds.Contains(packet.MessageId)).ToArray();
        var metadata = new List<object>();
        var counters = new Dictionary<ushort, int>();

        foreach (GameHeader packet in selected)
        {
            int index = counters.GetValueOrDefault(packet.MessageId) + 1;
            counters[packet.MessageId] = index;
            string direction = packet.Direction == TrafficDirection.ClientToServer ? "c2s" : "s2c";
            string prefix = $"msg-{packet.MessageId}-{direction}-seq-{packet.Sequence}-{index}";
            string payloadPath = Path.Combine(outputDirectory, prefix + ".payload.bin");
            File.WriteAllBytes(payloadPath, packet.RawPayload);

            string? protoKeyPath = null;
            int? protoKeyLength = null;
            if (packet.MessageId == 112 && ProtobufWire.TryGetLengthDelimitedField(packet.RawPayload, 3, out byte[] encryptedKey))
            {
                protoKeyPath = Path.Combine(outputDirectory, prefix + ".proto-key-field3.bin");
                File.WriteAllBytes(protoKeyPath, encryptedKey);
                protoKeyLength = encryptedKey.Length;
            }

            metadata.Add(new
            {
                packet.MessageId,
                packet.Name,
                Direction = direction,
                packet.MessageType,
                packet.Sequence,
                packet.RpcId,
                packet.PayloadCrc,
                ExtendedHeaderHex = Convert.ToHexString(packet.ExtendedHeader),
                PayloadLength = packet.RawPayload.Length,
                PayloadSha256 = Convert.ToHexString(SHA256.HashData(packet.RawPayload)),
                PayloadFile = Path.GetFileName(payloadPath),
                ProtoKeyField3Length = protoKeyLength,
                ProtoKeyField3File = protoKeyPath is null ? null : Path.GetFileName(protoKeyPath)
            });
        }

        string metadataPath = Path.Combine(outputDirectory, "metadata.json");
        string json = JsonSerializer.Serialize(new
        {
            SourceCapture = capturePath,
            RequestedMessageIds = messageIds,
            ExtractedCount = selected.Length,
            Packets = metadata
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(metadataPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Console.WriteLine($"已导出 {selected.Length} 个 payload：{outputDirectory}");
        Console.WriteLine($"元数据：{metadataPath}");
    }
}

internal static class ProtobufWire
{
    public static bool TryGetLengthDelimitedField(ReadOnlySpan<byte> data, int wantedField, out byte[] value)
    {
        value = [];
        int offset = 0;
        while (offset < data.Length)
        {
            if (!TryReadVarint(data, ref offset, out ulong tag))
            {
                return false;
            }

            int field = (int)(tag >> 3);
            int wireType = (int)(tag & 7);
            switch (wireType)
            {
                case 0:
                    if (!TryReadVarint(data, ref offset, out _)) return false;
                    break;
                case 1:
                    if (offset + 8 > data.Length) return false;
                    offset += 8;
                    break;
                case 2:
                    if (!TryReadVarint(data, ref offset, out ulong lengthValue) || lengthValue > int.MaxValue) return false;
                    int length = (int)lengthValue;
                    if (offset + length > data.Length) return false;
                    if (field == wantedField)
                    {
                        value = data.Slice(offset, length).ToArray();
                        return true;
                    }
                    offset += length;
                    break;
                case 5:
                    if (offset + 4 > data.Length) return false;
                    offset += 4;
                    break;
                default:
                    return false;
            }
        }

        return false;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int offset, out ulong value)
    {
        value = 0;
        for (int shift = 0; shift < 64 && offset < data.Length; shift += 7)
        {
            byte current = data[offset++];
            value |= (ulong)(current & 0x7F) << shift;
            if ((current & 0x80) == 0)
            {
                return true;
            }
        }

        return false;
    }
}
