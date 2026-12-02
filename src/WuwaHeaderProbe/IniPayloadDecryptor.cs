using System.Numerics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace WuwaHeaderProbe;

internal static partial class IniPayloadDecryptor
{
    public static void DecryptFiles(
        string encryptedSessionKeyPath,
        string iniPath,
        string encryptedPayloadPath,
        uint sequence,
        int expectedDecompressedLength,
        string outputPath)
    {
        byte[] encryptedSessionKey = File.ReadAllBytes(encryptedSessionKeyPath);
        byte[] encryptedPayload = File.ReadAllBytes(encryptedPayloadPath);
        byte[] sessionKey = DecryptSessionKey(encryptedSessionKey, File.ReadAllText(iniPath));

        try
        {
            byte[] output = PayloadDecryptor.DecryptAndDecompress(
                encryptedPayload,
                sequence,
                sessionKey,
                expectedDecompressedLength);
            string? outputDirectory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDirectory)) Directory.CreateDirectory(outputDirectory);
            File.WriteAllBytes(outputPath, output);
            Console.WriteLine($"RSA/AES 解密并解压成功：{output.Length} 字节");
            Console.WriteLine($"输出 SHA-256：{Convert.ToHexString(SHA256.HashData(output))}");
            Console.WriteLine($"输出文件：{outputPath}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sessionKey);
        }
    }

    public static byte[] DecryptSessionKey(ReadOnlySpan<byte> ciphertext, string iniText)
    {
        Match match = ClientPrivateKeyRegex().Match(iniText);
        if (!match.Success)
        {
            throw new InvalidDataException("DefaultKuroNetwork.ini 中未找到 ClientPrivateKey 的 n/e/d 参数。");
        }

        byte[] modulus = Convert.FromBase64String(match.Groups[1].Value);
        byte[] exponent = Convert.FromBase64String(match.Groups[2].Value);
        byte[] privateExponent = Convert.FromBase64String(match.Groups[3].Value);
        try
        {
            if (modulus.Length != 256 || exponent.Length == 0 || privateExponent.Length != modulus.Length)
            {
                throw new InvalidDataException(
                    $"ClientPrivateKey 参数长度异常：n={modulus.Length}, e={exponent.Length}, d={privateExponent.Length}。");
            }
            if (ciphertext.Length != modulus.Length)
            {
                throw new CryptographicException(
                    $"RSA 密文长度 {ciphertext.Length} 与模数长度 {modulus.Length} 不一致。");
            }

            // Kuro's Unreal config serializes RSA BigInteger components in little-endian order.
            // The network ciphertext and PKCS#1 encoded message remain big-endian.
            var n = new BigInteger(modulus, isUnsigned: true, isBigEndian: false);
            var d = new BigInteger(privateExponent, isUnsigned: true, isBigEndian: false);
            var c = new BigInteger(ciphertext, isUnsigned: true, isBigEndian: true);
            if (c >= n)
            {
                throw new CryptographicException("RSA 密文整数不小于模数。");
            }

            byte[] minimal = BigInteger.ModPow(c, d, n).ToByteArray(isUnsigned: true, isBigEndian: true);
            if (minimal.Length > modulus.Length)
            {
                throw new CryptographicException("RSA 模幂结果超过模数长度。");
            }

            byte[] encoded = new byte[modulus.Length];
            minimal.CopyTo(encoded.AsSpan(encoded.Length - minimal.Length));
            CryptographicOperations.ZeroMemory(minimal);
            try
            {
                return UnpadPkcs1Type2(encoded);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encoded);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(modulus);
            CryptographicOperations.ZeroMemory(exponent);
            CryptographicOperations.ZeroMemory(privateExponent);
        }
    }

    private static byte[] UnpadPkcs1Type2(ReadOnlySpan<byte> encoded)
    {
        if (encoded.Length < 11 || encoded[0] != 0 || encoded[1] != 2)
        {
            throw new CryptographicException("RSA 解包失败：不是 PKCS#1 v1.5 type 2 编码块。");
        }

        int separator = encoded[2..].IndexOf((byte)0);
        if (separator < 0)
        {
            throw new CryptographicException("RSA 解包失败：找不到 PKCS#1 分隔符。");
        }
        separator += 2;
        if (separator < 10)
        {
            throw new CryptographicException("RSA 解包失败：PKCS#1 随机填充不足 8 字节。");
        }

        byte[] message = encoded[(separator + 1)..].ToArray();
        if (message.Length != 32)
        {
            CryptographicOperations.ZeroMemory(message);
            throw new CryptographicException($"RSA 解密结果不是 32 字节会话密钥（实际 {message.Length}）。");
        }
        return message;
    }

    [GeneratedRegex(
        "ClientPrivateKey=\\(Modulus=\"([^\"]+)\",Exponent=\"([^\"]+)\",PrivateExponent=\"([^\"]+)\"\\)",
        RegexOptions.CultureInvariant)]
    private static partial Regex ClientPrivateKeyRegex();
}
