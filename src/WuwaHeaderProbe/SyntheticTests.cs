using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace WuwaHeaderProbe;

internal static class SyntheticTests
{
    public static int Run()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"wuwa-header-probe-{Guid.NewGuid():N}.pcapng");
        try
        {
            byte[] request35 = BuildGamePacket(1, 101, 7, 19007, [0x08, 0x01]);
            byte[] response35 = BuildGamePacket(2, 102, 7, 18549, Enumerable.Range(0, 97).Select(i => (byte)i).ToArray());
            byte[] request36 = BuildGamePacket(1, 103, 8, 18849, [0x08, 0x02]);
            byte[] response36 = BuildGamePacket(2, 104, 8, 28221, Enumerable.Range(0, 83).Select(i => (byte)(255 - i)).ToArray());

            int split = response35.Length / 2;
            var frames = new List<byte[]>
            {
                BuildEthernetUdp("10.0.0.2", 50123, "203.0.113.9", 13101,
                    BuildKcpDatagram(0x10203040, 0, 900, request35)),
                BuildEthernetUdp("10.0.0.2", 50123, "203.0.113.9", 13101,
                    BuildKcpDatagram(0x10203040, 0, 901, request36)),
                BuildEthernetUdp("203.0.113.9", 13101, "10.0.0.2", 50123,
                    BuildKcpDatagram(0x10203040, 1, 1200, response35[..split])),
                BuildEthernetUdp("203.0.113.9", 13101, "10.0.0.2", 50123,
                    BuildKcpDatagram(0x10203040, 0, 1201, response35[split..])),
                BuildEthernetUdp("203.0.113.9", 13101, "10.0.0.2", 50123,
                    BuildKcpDatagram(0x10203040, 0, 1202, response36))
            };

            WritePcapNg(tempPath, frames);
            ProbeReport report = ProbeAnalyzer.Analyze(tempPath);
            bool has35Request = report.Hits.Any(h => h.MessageId == 19007 && h.Direction == TrafficDirection.ClientToServer && h.ProtocolProfile == "3.5 LIVE");
            bool has35Response = report.Hits.Any(h => h.MessageId == 18549 && h.Direction == TrafficDirection.ServerToClient && h.ProtocolProfile == "3.5 LIVE");
            bool has36Request = report.Hits.Any(h => h.MessageId == 18849 && h.Direction == TrafficDirection.ClientToServer && h.ProtocolProfile == "3.6 LIVE");
            bool has36Response = report.Hits.Any(h => h.MessageId == 28221 && h.Direction == TrafficDirection.ServerToClient && h.ProtocolProfile == "3.6 LIVE");
            bool packetPassed = has35Request && has35Response && has36Request && has36Response && report.GamePackets.Count == 4 && report.DatagramCrcFailures == 0;
            bool cryptoPassed = RunCryptoRoundTrip();
            bool achievementExportPassed = RunAchievementExportRoundTrip();
            bool liveMemoryReadPassed = RunLiveMemoryReadRoundTrip();
            bool imageValidationPassed = RunImageValidationRoundTrip();
            bool readFailureDiagnosticsPassed = !OperatingSystem.IsWindows() ||
                LiveAchievementScanner.ValidateReadFailureDiagnosticsForTest();
            bool passed = packetPassed && cryptoPassed && achievementExportPassed && liveMemoryReadPassed &&
                imageValidationPassed && readFailureDiagnosticsPassed;

            Console.WriteLine(passed
                ? "自检通过：3.5/3.6 消息头、3.5/3.6/3.7/3.8 成就 JSON、密码链与只读解析均通过合成往返验证。"
                : "自检失败：解析结果与预期不符。");

            if (!passed)
            {
                ReportPrinter.Print(report, showAll: true);
                return 1;
            }

            return 0;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static bool RunCryptoRoundTrip()
    {
        const uint sequence = 474;
        byte[] sessionKey = SHA256.HashData(Encoding.UTF8.GetBytes("WuwaHeaderProbe deterministic crypto self-test"));
        byte[] original = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("achievement-protobuf-roundtrip|", 500)));
        byte[] compressed;
        using (var compressedStream = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressedStream, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                zlib.Write(original);
            }
            compressed = compressedStream.ToArray();
        }

        PayloadDecryptor.ApplyKuroMagic(sequence, sessionKey, compressed);
        byte[] encryptedPayload;
        using (Aes aes = Aes.Create())
        {
            aes.KeySize = 256;
            aes.Key = sessionKey;
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.PKCS7;
            using ICryptoTransform encryptor = aes.CreateEncryptor();
            encryptedPayload = encryptor.TransformFinalBlock(compressed, 0, compressed.Length);
        }

        using RSA rsa = RSA.Create(2048);
        byte[] encryptedSessionKey = rsa.Encrypt(sessionKey, RSAEncryptionPadding.Pkcs1);
        byte[] decryptedSessionKey = PayloadDecryptor.DecryptSessionKey(encryptedSessionKey, rsa.ExportRSAPrivateKeyPem());
        try
        {
            byte[] roundTrip = PayloadDecryptor.DecryptAndDecompress(encryptedPayload, sequence, decryptedSessionKey, original.Length);
            return roundTrip.AsSpan().SequenceEqual(original);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decryptedSessionKey);
            CryptographicOperations.ZeroMemory(sessionKey);
        }
    }

    private static bool RunAchievementExportRoundTrip()
    {
        foreach (AchievementProtocolProfile profile in AchievementProtocolProfiles.All)
        {
            byte[] firstProgress = BuildProtoMessage(
                ProtoVarint(1, 3),
                ProtoVarint(2, 3));
            byte[] firstAchievement = BuildProtoMessage(
                ProtoVarint(1, 100101),
                ProtoVarint(2, 1_755_000_000),
                ProtoVarint(3, 1),
                ProtoBytes(4, firstProgress));
            byte[] secondProgress = BuildProtoMessage(
                ProtoVarint(1, 4),
                ProtoVarint(2, 10));
            byte[] secondAchievement = BuildProtoMessage(
                ProtoVarint(1, 100102),
                ProtoBytes(4, secondProgress));
            byte[] groupEntry = BuildProtoMessage(
                ProtoVarint(1, 1001),
                ProtoVarint(2, 1_755_000_100));
            byte[] groupInfo = BuildProtoMessage(
                ProtoBytes(1, groupEntry),
                ProtoBytes(2, firstAchievement),
                ProtoBytes(2, secondAchievement));
            byte[] responsePayload = BuildProtoMessage(
                ProtoBytes((int)profile.GroupInfoListField, groupInfo),
                ProtoVarint((int)profile.StarCountField, 77),
                ProtoVarint((int)profile.FinishCountField, 1));

            AchievementInfoResponseExport parsed = AchievementResponseExporter.Parse(responsePayload, profile);
            string json = AchievementResponseExporter.Serialize(parsed);
            bool profilePassed =
                parsed.AchievementFinishedStar == 77 &&
                parsed.FinishedAchievementNum == 1 &&
                parsed.AchievementGroupInfoList.Count == 1 &&
                parsed.AchievementGroupInfoList[0].AchievementGroupEntry?.Id == 1001 &&
                parsed.AchievementGroupInfoList[0].AchievementEntryList.Count == 2 &&
                parsed.AchievementGroupInfoList[0].AchievementEntryList[0].Id == 100101 &&
                parsed.AchievementGroupInfoList[0].AchievementEntryList[0].Progress?.CurProgress == 3 &&
                parsed.AchievementGroupInfoList[0].AchievementEntryList[1].Progress?.TotalProgress == 10 &&
                json.Contains("\"AchievementInfoResponse\"", StringComparison.Ordinal) &&
                json.Contains("\"achievement_group_info_list\"", StringComparison.Ordinal) &&
                json.Contains("\"cur_progress\"", StringComparison.Ordinal);

            if (!profilePassed) return false;
        }

        return true;
    }

    private static bool RunLiveMemoryReadRoundTrip()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return true;

        AchievementProtocolProfile profile = AchievementProtocolProfiles.Version36Live;
        var responseFields = new List<byte[]>();
        for (int groupIndex = 0; groupIndex < 4; groupIndex++)
        {
            var groupFields = new List<byte[]>
            {
                ProtoBytes(1, BuildProtoMessage(ProtoVarint(1, (ulong)(2000 + groupIndex))))
            };
            for (int entryIndex = 0; entryIndex < 8; entryIndex++)
            {
                int id = 2_000_000 + groupIndex * 100 + entryIndex;
                byte[] entry = BuildProtoMessage(
                    ProtoVarint(1, (ulong)id),
                    ProtoBytes(4, BuildProtoMessage(ProtoVarint(1, 1), ProtoVarint(2, 2))));
                groupFields.Add(ProtoBytes(2, entry));
            }

            responseFields.Add(ProtoBytes(
                (int)profile.GroupInfoListField,
                BuildProtoMessage(groupFields.ToArray())));
        }

        responseFields.Add(ProtoVarint((int)profile.StarCountField, 99));
        responseFields.Add(ProtoVarint((int)profile.FinishCountField, 32));

        byte[] fixture = BuildProtoMessage(responseFields.ToArray());
        GCHandle pinned = GCHandle.Alloc(fixture, GCHandleType.Pinned);
        try
        {
            LiveAchievementScanResult result = LiveAchievementScanner.ScanCurrentProcessForTest(
                profile,
                CancellationToken.None);
            if (result.ReadBytes == 0 || result.Response is null ||
                result.BestGroups < 4 || result.BestEntries < 32 ||
                result.Response.AchievementFinishedStar != 99 || result.Response.FinishedAchievementNum != 32)
            {
                return false;
            }

            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try
            {
                LiveAchievementScanner.ScanCurrentProcessForTest(profile, cancellation.Token);
                return false;
            }
            catch (OperationCanceledException)
            {
                return true;
            }
        }
        finally
        {
            GC.KeepAlive(fixture);
            pinned.Free();
            CryptographicOperations.ZeroMemory(fixture);
        }
    }

    private static bool RunImageValidationRoundTrip()
    {
        string queriedProcessPath = LiveAchievementScanner.QueryCurrentProcessImagePathForTest();
        string? expectedProcessPath = Environment.ProcessPath;
        if (expectedProcessPath is null ||
            queriedProcessPath.Length <= 1 ||
            !Path.GetFileName(queriedProcessPath).Equals(
                Path.GetFileName(expectedProcessPath),
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string tempDirectory = Path.Combine(Path.GetTempPath(), $"wuwa-image-validation-{Guid.NewGuid():N}");
        string tempImage = Path.Combine(tempDirectory, "Client-Win64-Shipping.exe");
        Directory.CreateDirectory(tempDirectory);
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes("WuwaHeaderProbe image validation fixture"));
        try
        {
            File.WriteAllBytes(tempImage, bytes);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            LiveAchievementScanner.ValidateKnownImage(tempImage, Path.GetFileName(tempImage), bytes.Length, hash);

            bytes[0] ^= 0xFF;
            File.WriteAllBytes(tempImage, bytes);
            try
            {
                LiveAchievementScanner.ValidateKnownImage(tempImage, Path.GetFileName(tempImage), bytes.Length, hash);
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (File.Exists(tempImage)) File.Delete(tempImage);
            if (Directory.Exists(tempDirectory)) Directory.Delete(tempDirectory);
        }
    }

    private static byte[] BuildProtoMessage(params byte[][] fields)
    {
        int length = fields.Sum(field => field.Length);
        byte[] message = new byte[length];
        int offset = 0;
        foreach (byte[] field in fields)
        {
            field.CopyTo(message, offset);
            offset += field.Length;
        }
        return message;
    }

    private static byte[] ProtoVarint(int field, ulong value)
    {
        var output = new List<byte>();
        WriteProtoVarint(output, ((ulong)field << 3) | 0);
        WriteProtoVarint(output, value);
        return output.ToArray();
    }

    private static byte[] ProtoBytes(int field, byte[] value)
    {
        var output = new List<byte>();
        WriteProtoVarint(output, ((ulong)field << 3) | 2);
        WriteProtoVarint(output, (ulong)value.Length);
        output.AddRange(value);
        return output.ToArray();
    }

    private static void WriteProtoVarint(List<byte> output, ulong value)
    {
        while (value >= 0x80)
        {
            output.Add((byte)(value | 0x80));
            value >>= 7;
        }
        output.Add((byte)value);
    }

    private static byte[] BuildGamePacket(byte type, uint sequence, ushort rpcId, ushort messageId, byte[] payload)
    {
        bool push = type is 4 or 20;
        bool extended = type is 17 or 18 or 20;
        int headerSize = 3 + 1 + 4 + (push ? 0 : 2) + 2 + 4 + (extended ? 4 : 0);
        byte[] packet = new byte[headerSize + payload.Length];
        int declared = packet.Length - 3;
        packet[0] = (byte)declared;
        packet[1] = (byte)(declared >> 8);
        packet[2] = (byte)(declared >> 16);
        packet[3] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), sequence);
        int cursor = 8;
        if (!push)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(cursor, 2), rpcId);
            cursor += 2;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(cursor, 2), messageId);
        cursor += 2;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(cursor, 4), Crc32.Compute(payload));
        cursor += 4;
        if (extended)
        {
            cursor += 4;
        }

        payload.CopyTo(packet, cursor);
        return packet;
    }

    private static byte[] BuildKcpDatagram(uint conversation, byte fragment, uint sequence, byte[] payload)
    {
        byte[] datagram = new byte[24 + payload.Length + 4];
        BinaryPrimitives.WriteUInt32LittleEndian(datagram.AsSpan(0, 4), conversation);
        datagram[4] = 81;
        datagram[5] = fragment;
        BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(6, 2), 256);
        BinaryPrimitives.WriteUInt32LittleEndian(datagram.AsSpan(12, 4), sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(datagram.AsSpan(20, 4), (uint)payload.Length);
        payload.CopyTo(datagram, 24);
        BinaryPrimitives.WriteUInt32LittleEndian(datagram.AsSpan(datagram.Length - 4, 4), Crc32.Compute(datagram.AsSpan(0, datagram.Length - 4)));
        return datagram;
    }

    private static byte[] BuildEthernetUdp(string sourceIp, ushort sourcePort, string destinationIp, ushort destinationPort, byte[] payload)
    {
        byte[] source = System.Net.IPAddress.Parse(sourceIp).GetAddressBytes();
        byte[] destination = System.Net.IPAddress.Parse(destinationIp).GetAddressBytes();
        byte[] frame = new byte[14 + 20 + 8 + payload.Length];
        for (int i = 0; i < 12; i++)
        {
            frame[i] = (byte)(i + 1);
        }

        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(12, 2), 0x0800);
        int ip = 14;
        frame[ip] = 0x45;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(ip + 2, 2), (ushort)(20 + 8 + payload.Length));
        frame[ip + 8] = 64;
        frame[ip + 9] = 17;
        source.CopyTo(frame, ip + 12);
        destination.CopyTo(frame, ip + 16);
        int udp = ip + 20;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(udp, 2), sourcePort);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(udp + 2, 2), destinationPort);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(udp + 4, 2), (ushort)(8 + payload.Length));
        payload.CopyTo(frame, udp + 8);
        return frame;
    }

    private static void WritePcapNg(string path, IReadOnlyList<byte[]> frames)
    {
        using FileStream stream = File.Create(path);
        using var writer = new BinaryWriter(stream);

        writer.Write(0x0A0D0D0Au);
        writer.Write(28u);
        writer.Write(0x1A2B3C4Du);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write(-1L);
        writer.Write(28u);

        writer.Write(1u);
        writer.Write(20u);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write(65535u);
        writer.Write(20u);

        uint timestamp = 1;
        foreach (byte[] frame in frames)
        {
            int paddedLength = (frame.Length + 3) & ~3;
            uint blockLength = (uint)(32 + paddedLength);
            writer.Write(6u);
            writer.Write(blockLength);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(timestamp++);
            writer.Write((uint)frame.Length);
            writer.Write((uint)frame.Length);
            writer.Write(frame);
            writer.Write(new byte[paddedLength - frame.Length]);
            writer.Write(blockLength);
        }
    }
}
