using System.IO;
using System.Security.Cryptography;

namespace KrakenUnlocker;

// ─── HOW TO UPDATE EVENT DATA ────────────────────────────────────────────────
// 1. Edit files in %USERPROFILE%\Documents\KrakenXboxUnlocker\Events\
//    - Data.json: add game entry to "SupportedTitleIDs" array + game node with achievements
//    - {TitleID}.json: per-game event request templates
//    - meta.json: bump "Timestamp" to a value newer than the current one
// 2. Zip the updated Events folder contents into Events.zip
//    - PowerShell: Compress-Archive -Path .\Events\*.json -DestinationPath Events.zip
// 3. Encrypt the zip:
//    - Run the encryptor tool: cd C:\tmp\encryptor && dotnet run
//    - It reads C:\tmp\events.zip and writes C:\tmp\events.enc
//    - If you don't have the encryptor, copy events.zip to C:\tmp\events.zip first
// 4. Push to the Events-Data branch on 9bry/KrakenUnlocker:
//    - git clone --branch Events-Data https://github.com/9bry/KrakenUnlocker.git
//    - Replace Events.enc and meta.json
//    - git add -A && git commit -m "update events" && git push
// 5. The app auto-downloads and decrypts on next launch for affected users
// ──────────────────────────────────────────────────────────────────────────────

internal static class EventDataCryptor
{
    private static readonly byte[] _EventKey = new byte[] {
        0x45, 0x76, 0x65, 0x6E, 0x74, 0x73, 0x5F, 0x44,
        0x61, 0x74, 0x61, 0x5F, 0x4B, 0x72, 0x61, 0x6B,
        0x65, 0x6E, 0x5F, 0x41, 0x45, 0x53, 0x5F, 0x32,
        0x35, 0x36, 0x5F, 0x45, 0x6E, 0x63, 0x72, 0x79
    };

    private static byte[] DeriveKey(byte[] iv)
    {
        using var derive = new Rfc2898DeriveBytes(_EventKey, iv, 1000, HashAlgorithmName.SHA256);
        return derive.GetBytes(32);
    }

    public static byte[] Decrypt(byte[] encrypted)
    {
        if (encrypted.Length < 16)
            return encrypted;

        var iv = encrypted[..16];
        var ciphertext = encrypted[16..];
        var key = DeriveKey(iv);

        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
    }

    public static byte[] Encrypt(byte[] plaintext)
    {
        var iv = new byte[16];
        using (var rng = RandomNumberGenerator.Create())
            rng.GetBytes(iv);

        var key = DeriveKey(iv);

        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var encryptor = aes.CreateEncryptor();
        var ciphertext = encryptor.TransformFinalBlock(plaintext, 0, plaintext.Length);

        var result = new byte[iv.Length + ciphertext.Length];
        Buffer.BlockCopy(iv, 0, result, 0, iv.Length);
        Buffer.BlockCopy(ciphertext, 0, result, iv.Length, ciphertext.Length);
        return result;
    }
}
