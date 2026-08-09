using System;
using System.IO;
using System.Security.Cryptography;

class Program
{
    static readonly byte[] EventKey = new byte[] {
        0x45, 0x76, 0x65, 0x6E, 0x74, 0x73, 0x5F, 0x44,
        0x61, 0x74, 0x61, 0x5F, 0x4B, 0x72, 0x61, 0x6B,
        0x65, 0x6E, 0x5F, 0x41, 0x45, 0x53, 0x5F, 0x32,
        0x35, 0x36, 0x5F, 0x45, 0x6E, 0x63, 0x72, 0x79
    };

    static byte[] DeriveKey(byte[] iv)
    {
        using (var derive = new Rfc2898DeriveBytes(EventKey, iv, 1000, HashAlgorithmName.SHA256))
            return derive.GetBytes(32);
    }

    static void Main()
    {
        var plaintext = File.ReadAllBytes("C:\\tmp\\events.zip");
        var iv = new byte[16];
        using (var rng = RandomNumberGenerator.Create())
            rng.GetBytes(iv);
        var key = DeriveKey(iv);
        using (var aes = Aes.Create())
        {
            aes.Key = key;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using (var encryptor = aes.CreateEncryptor())
            {
                var ciphertext = encryptor.TransformFinalBlock(plaintext, 0, plaintext.Length);
                var result = new byte[iv.Length + ciphertext.Length];
                Buffer.BlockCopy(iv, 0, result, 0, iv.Length);
                Buffer.BlockCopy(ciphertext, 0, result, iv.Length, ciphertext.Length);
                File.WriteAllBytes("C:\\tmp\\events.enc", result);
                Console.WriteLine("Encrypted: " + result.Length + " bytes");
            }
        }

        // Verify by decrypting back
        var enc = File.ReadAllBytes("C:\\tmp\\events.enc");
        var decIv = enc[..16];
        var decCipher = enc[16..];
        var decKey = DeriveKey(decIv);
        using (var aes2 = Aes.Create())
        {
            aes2.Key = decKey;
            aes2.IV = decIv;
            aes2.Mode = CipherMode.CBC;
            aes2.Padding = PaddingMode.PKCS7;
            using (var dec = aes2.CreateDecryptor())
            {
                var plain = dec.TransformFinalBlock(decCipher, 0, decCipher.Length);
                Console.WriteLine("Decrypted: " + plain.Length + " bytes (original: " + plaintext.Length + ")");
                Console.WriteLine("Match: " + (plain.Length == plaintext.Length));
            }
        }
    }
}
