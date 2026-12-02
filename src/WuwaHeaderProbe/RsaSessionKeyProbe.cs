using System.Numerics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace WuwaHeaderProbe;

internal static partial class RsaSessionKeyProbe
{
    private sealed record RsaOperation(string Name, byte[] Modulus, byte[] Exponent);

    public static void ProbeFiles(
        string encryptedSessionKeyPath,
        string iniPath,
        string encryptedPayloadPath,
        uint sequence,
        int expectedDecompressedLength,
        string outputPath)
    {
        byte[] encryptedSessionKey = File.ReadAllBytes(encryptedSessionKeyPath);
        byte[] encryptedPayload = File.ReadAllBytes(encryptedPayloadPath);
        string iniText = File.ReadAllText(iniPath);
        List<RsaOperation> operations = ParseOperations(iniText);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        int transforms = 0;
        int candidateKeys = 0;

        try
        {
            foreach (RsaOperation operation in operations)
            {
                foreach (bool modulusBigEndian in new[] { false, true })
                foreach (bool exponentBigEndian in new[] { false, true })
                foreach (bool ciphertextBigEndian in new[] { true, false })
                {
                    BigInteger modulus = new(operation.Modulus, isUnsigned: true, isBigEndian: modulusBigEndian);
                    BigInteger exponent = new(operation.Exponent, isUnsigned: true, isBigEndian: exponentBigEndian);
                    BigInteger ciphertext = new(encryptedSessionKey, isUnsigned: true, isBigEndian: ciphertextBigEndian);
                    if (modulus <= 1 || exponent <= 1 || ciphertext >= modulus) continue;

                    byte[] minimal = BigInteger.ModPow(ciphertext, exponent, modulus)
                        .ToByteArray(isUnsigned: true, isBigEndian: true);
                    if (minimal.Length > operation.Modulus.Length) continue;

                    byte[] block = new byte[operation.Modulus.Length];
                    minimal.CopyTo(block.AsSpan(block.Length - minimal.Length));
                    CryptographicOperations.ZeroMemory(minimal);
                    transforms++;

                    foreach ((string format, byte[] key) in EnumerateCandidates(block))
                    {
                        string digest = Convert.ToHexString(SHA256.HashData(key));
                        if (!seenKeys.Add(digest))
                        {
                            CryptographicOperations.ZeroMemory(key);
                            continue;
                        }

                        candidateKeys++;
                        try
                        {
                            byte[] plain = PayloadDecryptor.DecryptAndDecompress(
                                encryptedPayload,
                                sequence,
                                key,
                                expectedDecompressedLength);
                            string? directory = Path.GetDirectoryName(outputPath);
                            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                            File.WriteAllBytes(outputPath, plain);
                            Console.WriteLine("RSA 路径探测成功。");
                            Console.WriteLine(
                                $"路径：{operation.Name}; n={(modulusBigEndian ? "BE" : "LE")}; " +
                                $"exp={(exponentBigEndian ? "BE" : "LE")}; cipher={(ciphertextBigEndian ? "BE" : "LE")}; {format}");
                            Console.WriteLine($"明文：{plain.Length} 字节；SHA-256={Convert.ToHexString(SHA256.HashData(plain))}");
                            Console.WriteLine($"输出文件：{outputPath}");
                            CryptographicOperations.ZeroMemory(plain);
                            return;
                        }
                        catch (CryptographicException)
                        {
                        }
                        catch (InvalidDataException)
                        {
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(key);
                        }
                    }

                    CryptographicOperations.ZeroMemory(block);
                }
            }
        }
        finally
        {
            foreach (RsaOperation operation in operations)
            {
                CryptographicOperations.ZeroMemory(operation.Modulus);
                CryptographicOperations.ZeroMemory(operation.Exponent);
            }
        }

        throw new CryptographicException(
            $"RSA 探测未找到可解开该数据包的 32 字节会话密钥（测试 {transforms} 个模幂结果、{candidateKeys} 个候选）。");
    }

    private static List<RsaOperation> ParseOperations(string iniText)
    {
        Match client = ClientPrivateKeyRegex().Match(iniText);
        Match server = ServerPublicKeyRegex().Match(iniText);
        if (!client.Success || !server.Success)
        {
            throw new InvalidDataException("INI 中缺少 ClientPrivateKey 或 ServerPublicKey。");
        }

        byte[] clientModulus = Convert.FromBase64String(client.Groups[1].Value);
        return
        [
            new("client-private", clientModulus.ToArray(), Convert.FromBase64String(client.Groups[3].Value)),
            new("client-public", clientModulus.ToArray(), Convert.FromBase64String(client.Groups[2].Value)),
            new("server-public", Convert.FromBase64String(server.Groups[1].Value), Convert.FromBase64String(server.Groups[2].Value)),
        ];
    }

    private static IEnumerable<(string Format, byte[] Key)> EnumerateCandidates(byte[] bigEndianBlock)
    {
        foreach ((string orientation, byte[] block) in new[]
        {
            ("block-BE", bigEndianBlock.ToArray()),
            ("block-LE", bigEndianBlock.Reverse().ToArray()),
        })
        {
            byte[]? message = TryUnpadPkcs1(block, 1);
            if (message is not null)
            {
                foreach ((string window, byte[] windowKey) in EnumerateWindows(message))
                    yield return ($"{orientation}/PKCS1-type1/message-{message.Length}/{window}", windowKey);
                CryptographicOperations.ZeroMemory(message);
            }
            message = TryUnpadPkcs1(block, 2);
            if (message is not null)
            {
                foreach ((string window, byte[] windowKey) in EnumerateWindows(message))
                    yield return ($"{orientation}/PKCS1-type2/message-{message.Length}/{window}", windowKey);
                CryptographicOperations.ZeroMemory(message);
            }

            byte[]? key = TryUnpadOaep(block, HashAlgorithmName.SHA1);
            if (key is not null) yield return ($"{orientation}/OAEP-SHA1", key);
            key = TryUnpadOaep(block, HashAlgorithmName.SHA256);
            if (key is not null) yield return ($"{orientation}/OAEP-SHA256", key);

            yield return ($"{orientation}/raw-first32", block[..32].ToArray());
            yield return ($"{orientation}/raw-last32", block[^32..].ToArray());
            CryptographicOperations.ZeroMemory(block);
        }
    }

    private static byte[]? TryUnpadPkcs1(ReadOnlySpan<byte> block, byte type)
    {
        if (block.Length < 43 || block[0] != 0 || block[1] != type) return null;
        int relative = block[2..].IndexOf((byte)0);
        if (relative < 8) return null;
        int separator = relative + 2;
        ReadOnlySpan<byte> padding = block[2..separator];
        if (type == 1 && padding.IndexOfAnyExcept((byte)0xff) >= 0) return null;
        if (type == 2 && padding.IndexOf((byte)0) >= 0) return null;
        ReadOnlySpan<byte> message = block[(separator + 1)..];
        return message.Length is >= 32 and <= 128 ? message.ToArray() : null;
    }

    private static IEnumerable<(string Window, byte[] Key)> EnumerateWindows(byte[] message)
    {
        for (int offset = 0; offset <= message.Length - 32; offset++)
        {
            yield return ($"offset-{offset}", message.AsSpan(offset, 32).ToArray());
        }
    }

    private static byte[]? TryUnpadOaep(ReadOnlySpan<byte> block, HashAlgorithmName algorithm)
    {
        int hashLength = algorithm == HashAlgorithmName.SHA1 ? 20 : 32;
        if (block.Length < (2 * hashLength) + 34 || block[0] != 0) return null;

        byte[] maskedSeed = block.Slice(1, hashLength).ToArray();
        byte[] maskedDb = block[(1 + hashLength)..].ToArray();
        byte[] seedMask = Mgf1(maskedDb, hashLength, algorithm);
        Xor(maskedSeed, seedMask);
        byte[] dbMask = Mgf1(maskedSeed, maskedDb.Length, algorithm);
        Xor(maskedDb, dbMask);
        byte[] emptyHash = Hash(Array.Empty<byte>(), algorithm);
        bool labelMatches = CryptographicOperations.FixedTimeEquals(maskedDb.AsSpan(0, hashLength), emptyHash);
        CryptographicOperations.ZeroMemory(seedMask);
        CryptographicOperations.ZeroMemory(dbMask);
        CryptographicOperations.ZeroMemory(emptyHash);
        CryptographicOperations.ZeroMemory(maskedSeed);
        if (!labelMatches)
        {
            CryptographicOperations.ZeroMemory(maskedDb);
            return null;
        }

        int separator = hashLength;
        while (separator < maskedDb.Length && maskedDb[separator] == 0) separator++;
        if (separator >= maskedDb.Length || maskedDb[separator] != 1)
        {
            CryptographicOperations.ZeroMemory(maskedDb);
            return null;
        }

        byte[] message = maskedDb[(separator + 1)..];
        CryptographicOperations.ZeroMemory(maskedDb);
        if (message.Length == 32) return message;
        CryptographicOperations.ZeroMemory(message);
        return null;
    }

    private static byte[] Mgf1(ReadOnlySpan<byte> seed, int length, HashAlgorithmName algorithm)
    {
        byte[] output = new byte[length];
        byte[] input = new byte[seed.Length + 4];
        seed.CopyTo(input);
        for (uint counter = 0, offset = 0; offset < output.Length; counter++)
        {
            input[^4] = (byte)(counter >> 24);
            input[^3] = (byte)(counter >> 16);
            input[^2] = (byte)(counter >> 8);
            input[^1] = (byte)counter;
            byte[] digest = Hash(input, algorithm);
            int count = Math.Min(digest.Length, output.Length - (int)offset);
            digest.AsSpan(0, count).CopyTo(output.AsSpan((int)offset));
            offset += (uint)count;
            CryptographicOperations.ZeroMemory(digest);
        }
        CryptographicOperations.ZeroMemory(input);
        return output;
    }

    private static byte[] Hash(ReadOnlySpan<byte> input, HashAlgorithmName algorithm) =>
        algorithm == HashAlgorithmName.SHA1 ? SHA1.HashData(input) : SHA256.HashData(input);

    private static void Xor(Span<byte> target, ReadOnlySpan<byte> mask)
    {
        for (int i = 0; i < target.Length; i++) target[i] ^= mask[i];
    }

    [GeneratedRegex(
        "ClientPrivateKey=\\(Modulus=\"([^\"]+)\",Exponent=\"([^\"]+)\",PrivateExponent=\"([^\"]+)\"\\)",
        RegexOptions.CultureInvariant)]
    private static partial Regex ClientPrivateKeyRegex();

    [GeneratedRegex(
        "ServerPublicKey=\\(Modulus=\"([^\"]+)\",Exponent=\"([^\"]+)\"\\)",
        RegexOptions.CultureInvariant)]
    private static partial Regex ServerPublicKeyRegex();
}
