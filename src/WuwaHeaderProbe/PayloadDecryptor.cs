using System.IO.Compression;
using System.Security.Cryptography;

namespace WuwaHeaderProbe;

internal static class PayloadDecryptor
{
    public static void DecryptFiles(
        string encryptedSessionKeyPath,
        string privateKeyPath,
        string encryptedPayloadPath,
        uint sequence,
        int expectedDecompressedLength,
        string outputPath)
    {
        byte[] encryptedSessionKey = File.ReadAllBytes(encryptedSessionKeyPath);
        byte[] encryptedPayload = File.ReadAllBytes(encryptedPayloadPath);
        string privateKeyPem = File.ReadAllText(privateKeyPath);
        byte[] sessionKey = DecryptSessionKey(encryptedSessionKey, privateKeyPem);

        try
        {
            byte[] output = DecryptAndDecompress(encryptedPayload, sequence, sessionKey, expectedDecompressedLength);
            string? outputDirectory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDirectory)) Directory.CreateDirectory(outputDirectory);
            File.WriteAllBytes(outputPath, output);
            Console.WriteLine($"解密并解压成功：{output.Length} 字节");
            Console.WriteLine($"输出 SHA-256：{Convert.ToHexString(SHA256.HashData(output))}");
            Console.WriteLine($"输出文件：{outputPath}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sessionKey);
        }
    }

    public static byte[] DecryptSessionKey(ReadOnlySpan<byte> encryptedSessionKey, string privateKeyPem)
    {
        using RSA rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        byte[] sessionKey = rsa.Decrypt(encryptedSessionKey.ToArray(), RSAEncryptionPadding.Pkcs1);
        if (sessionKey.Length != 32)
        {
            CryptographicOperations.ZeroMemory(sessionKey);
            throw new CryptographicException($"RSA 解密结果不是 32 字节（实际 {sessionKey.Length}）。");
        }
        return sessionKey;
    }

    public static byte[] DecryptAndDecompress(
        ReadOnlySpan<byte> encryptedPayload,
        uint sequence,
        ReadOnlySpan<byte> sessionKey,
        int expectedDecompressedLength)
    {
        byte[] compressed = DecryptAesEcbPkcs7(encryptedPayload, sessionKey);
        ApplyKuroMagic(sequence, sessionKey, compressed);
        byte[] decompressed = DecompressZlib(compressed);

        if (expectedDecompressedLength > 0 && decompressed.Length != expectedDecompressedLength)
        {
            throw new InvalidDataException($"zlib 解压长度不符：预期 {expectedDecompressedLength}，实际 {decompressed.Length}。 ");
        }

        return decompressed;
    }

    public static void ApplyKuroMagic(uint sequence, ReadOnlySpan<byte> sessionKey, Span<byte> data)
    {
        if (sessionKey.Length != 32) throw new CryptographicException("会话密钥必须为 32 字节。");
        if (data.IsEmpty) return;

        uint keyIndex = sequence & 0x8000001F;
        if ((int)keyIndex < 0)
        {
            keyIndex = ((keyIndex - 1) | 0xFFFFFFE0) + 1;
        }

        data[(int)(sequence % (uint)data.Length)] ^= sessionKey[(int)keyIndex];
    }

    private static byte[] DecryptAesEcbPkcs7(ReadOnlySpan<byte> encryptedPayload, ReadOnlySpan<byte> sessionKey)
    {
        using Aes aes = Aes.Create();
        aes.KeySize = 256;
        aes.Key = sessionKey.ToArray();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.PKCS7;
        using ICryptoTransform decryptor = aes.CreateDecryptor();
        byte[] encrypted = encryptedPayload.ToArray();
        return decryptor.TransformFinalBlock(encrypted, 0, encrypted.Length);
    }

    private static byte[] DecompressZlib(ReadOnlySpan<byte> compressed)
    {
        using var input = new MemoryStream(compressed.ToArray(), writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }
}
