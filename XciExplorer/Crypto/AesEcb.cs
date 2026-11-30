using System;
using System.Security.Cryptography;

namespace XciExplorer.Crypto;

public static class AesEcb
{
    public static byte[] EncryptBlock(byte[] key, byte[] block)
    {
        if (block.Length != 16) throw new ArgumentException("AES block must be 16 bytes", nameof(block));
        using var aes = Aes.Create();
        aes.Key = key;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using var transform = aes.CreateEncryptor();
        return transform.TransformFinalBlock(block, 0, 16);
    }

    public static byte[] DecryptBlock(byte[] key, byte[] block)
    {
        if (block.Length != 16) throw new ArgumentException("AES block must be 16 bytes", nameof(block));
        using var aes = Aes.Create();
        aes.Key = key;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using var transform = aes.CreateDecryptor();
        return transform.TransformFinalBlock(block, 0, 16);
    }
}
