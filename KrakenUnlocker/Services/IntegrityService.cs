using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace KrakenUnlocker.Services
{
    /// <summary>
    /// Checks the running DLL hasn't been tampered with by comparing its SHA256 hash
    /// against a known-good hash published to GitHub releases.
    ///
    /// We hash the DLL (not the tiny static host exe). The exe is just an apphost shim
    /// whose bytes never change across builds, so hashing it would let someone swap the
    /// DLL and still pass the check.
    ///
    /// Fail-closed design:
    ///  - Fresh GitHub check passes/fails against the real release hash.
    ///  - If GitHub is unreachable, fall back to a locally cached HMAC-signed known-good
    ///    hash recorded the last time we verified online.
    ///  - If there is NO baseline at all (never verified online, no cache) we return
    ///    Unverifiable, which every caller treats as a hard block — never "allow".
    /// </summary>
    public static class IntegrityService
    {
        private static readonly byte[] _GitHubLatestUrl = new byte[] { 0x70, 0x53, 0x01, 0x1D, 0xB4, 0x59, 0x5A, 0x67, 0xAC, 0xC8, 0x7F, 0x96, 0xC3, 0x0D, 0x83, 0x9E, 0x49, 0xF3, 0xFC, 0x8F, 0xBB, 0x29, 0xB9, 0x86, 0x7D, 0x85, 0x6A, 0x03, 0xC3, 0xEB, 0x32, 0x17, 0xFE, 0x2C, 0xC5, 0x06, 0x4F, 0x71, 0xC7, 0xF9, 0x93, 0xED, 0x6E, 0x28, 0xC7, 0xDC, 0xC9, 0x49, 0x2D, 0x88, 0x10, 0xD0, 0x92, 0x25, 0x15, 0x89, 0xD0, 0xFE, 0x64, 0x3D, 0xE7, 0x9B, 0x1B, 0x34, 0x73, 0x04, 0x8B, 0x0E, 0x91, 0xF7, 0x1D, 0xF9, 0x1C, 0x16, 0x88, 0x1F, 0x88, 0x25, 0xEB, 0x1D, 0x84, 0x7B, 0xC8, 0x5C, 0xBE, 0x62, 0x01, 0x04, 0x39, 0xA5, 0xD6, 0xDA, 0xF0, 0xEE, 0xEB, 0x6A };
        private static readonly byte[] _HashFileName = new byte[] { 0xE5, 0xC0, 0xDE, 0x31, 0x80, 0x91, 0xE2, 0xEE, 0xEA, 0xAB, 0x01, 0x54, 0x0C, 0x37, 0xF4, 0x7E, 0x5D, 0x7D, 0x58, 0xE9, 0x92, 0x8E, 0xED, 0xA2, 0xAC, 0xDF, 0x05, 0x2C, 0x61, 0x22, 0x3D, 0xA5, 0xA4, 0x2B, 0x15, 0xD1, 0xD1, 0x58, 0xE4, 0x81, 0xDE, 0x14, 0x40, 0x1A, 0x41, 0xF3, 0x77, 0x75 };
        private static readonly byte[] _HmacKey = new byte[] { 0x5C, 0x0A, 0xF6, 0xE4, 0xA7, 0xDF, 0xE6, 0xD2, 0x31, 0x64, 0x9F, 0x0F, 0x42, 0x04, 0x4F, 0xB5, 0xDD, 0xCE, 0xC0, 0xC0, 0xA3, 0x14, 0x5A, 0x3B, 0x15, 0x3C, 0x78, 0xC4, 0x86, 0x47, 0xE4, 0xF9, 0x02, 0xC2, 0x05, 0x95, 0xB7, 0x33, 0xA4, 0x3A, 0x36, 0x72, 0xBC, 0x79, 0xE9, 0xD6, 0xE1, 0xC2 };

        private static string? _releasesUrl;
        private static string? _hashFileName;
        private static string? _hmacKey;

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

        // In-memory record of the last time we positively verified authenticity online.
        private static DateTime _lastVerifiedOnlineUtc;

        public enum IntegrityResult
        {
            Ok,            // Hash matches — DLL is clean (online or cached baseline)
            Tampered,      // Hash mismatch — DLL has been modified
            Unverifiable   // No baseline could be established — treat as HARD BLOCK by all callers
        }

        /// <summary>Timestamp (UTC) of the last positive online verification. Never resets.</summary>
        public static DateTime LastVerifiedOnlineUtc => _lastVerifiedOnlineUtc;

        /// <summary>Whether a positive identity verification happened within the given age.</summary>
        public static bool VerifiedOnlineWithin(TimeSpan age)
            => _lastVerifiedOnlineUtc != default && (DateTime.UtcNow - _lastVerifiedOnlineUtc) <= age;

        public static async Task<IntegrityResult> CheckAsync()
        {
            try
            {
                return await CheckCoreAsync();
            }
            catch
            {
                // Network/parse failure: try the cached baseline. If there is no cache,
                // fail closed (Unverifiable) instead of allowing.
                return CacheHash(out var cachedHash)
                    ? (string.Equals(CachedLocalHash(), cachedHash, StringComparison.OrdinalIgnoreCase)
                        ? IntegrityResult.Ok
                        : IntegrityResult.Tampered)
                    : IntegrityResult.Unverifiable;
            }
        }

        /// <summary>
        /// Action gate: cheap when we verified online recently, otherwise a real check.
        /// Throttled so the release loop doesn't re-fetch GitHub every item.
        /// Returns true only when the DLL is verifiably clean.
        /// </summary>
        public static async Task<bool> EnsureVerifiedAsync()
        {
            try
            {
                if (VerifiedOnlineWithin(TimeSpan.FromMinutes(10)))
                    return true;

                var result = await CheckAsync();
                if (result == IntegrityResult.Ok)
                    return true;

                // Even on a hard failure, if the cached baseline still matches the running
                // DLL we can keep working offline — authenticity was established earlier.
                return CacheHash(out var cachedHash)
                    && string.Equals(CachedLocalHash(), cachedHash, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                // Never throw from this gate: callers run it on background threads and an
                // IOException here (e.g. antivirus briefly locking the running DLL) would
                // crash the whole app. Fail closed with false instead.
                return false;
            }
        }

        private static string CachedLocalHash()
        {
            var dllPath = Path.Combine(AppContext.BaseDirectory, "KrakenXboxUnlocker.dll");
            if (!File.Exists(dllPath)) return string.Empty;
            try
            {
                using var stream = File.OpenRead(dllPath);
                using var sha = SHA256.Create();
                return Convert.ToHexString(sha.ComputeHash(stream)).ToLower();
            }
            catch
            {
                // File can be transiently locked (antivirus real-time scan, etc.).
                return string.Empty;
            }
        }

        private static async Task<IntegrityResult> CheckCoreAsync()
        {
            var localHash = CachedLocalHash();
            if (localHash.Length == 0) return IntegrityResult.Unverifiable;

            // Fetch the known-good hash from latest GitHub release asset
            Http.DefaultRequestHeaders.Clear();
            Http.DefaultRequestHeaders.Add("User-Agent", "KrakenXboxUnlocker");

            var releasesUrl = _releasesUrl ??= StringCryptor.Decode(_GitHubLatestUrl);
            var hashFileName = _hashFileName ??= StringCryptor.Decode(_HashFileName);
            var json = await Http.GetStringAsync(releasesUrl);
            var release = System.Text.Json.JsonDocument.Parse(json);

            string? hashFileUrl = null;
            foreach (var asset in release.RootElement.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() == hashFileName)
                {
                    hashFileUrl = asset.GetProperty("browser_download_url").GetString();
                    break;
                }
            }

            if (hashFileUrl == null) throw new InvalidOperationException("hash file not present");

            var remoteHash = (await Http.GetStringAsync(hashFileUrl)).Trim().ToLower();

            var matches = string.Equals(localHash, remoteHash, StringComparison.OrdinalIgnoreCase);
            if (matches)
            {
                _lastVerifiedOnlineUtc = DateTime.UtcNow;
                WriteCache(localHash);
                return IntegrityResult.Ok;
            }
            return IntegrityResult.Tampered;
        }

        // ── Local baseline cache (HMAC-signed) ────────────────────────────────
        private static string CacheFileName
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KrakenUnlocker");
                try { Directory.CreateDirectory(dir); } catch { }
                return Path.Combine(dir, ".idstate");
            }
        }

        private static byte[] HmacKeyBytes() => Encoding.UTF8.GetBytes(_hmacKey ??= StringCryptor.Decode(_HmacKey));

        private static string Sign(string payload)
        {
            using var hmac = new HMACSHA256(HmacKeyBytes());
            var sig = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLower();
            return $"{payload}.{sig}";
        }

        private static bool VerifyCacheLine(string line, out string payload)
        {
            payload = string.Empty;
            if (string.IsNullOrWhiteSpace(line)) return false;
            var dot = line.LastIndexOf('.');
            if (dot <= 0 || dot >= line.Length - 1) return false;
            var body = line[..dot];
            var sig = line[(dot + 1)..];
            using var hmac = new HMACSHA256(HmacKeyBytes());
            var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(body))).ToLower();
            if (!string.Equals(expected, sig, StringComparison.OrdinalIgnoreCase)) return false;
            payload = body;
            return true;
        }

        private static bool CacheHash(out string hash)
        {
            hash = string.Empty;
            try
            {
                if (!File.Exists(CacheFileName)) return false;
                var line = File.ReadAllText(CacheFileName).Trim();
                if (!VerifyCacheLine(line, out var payload)) return false;
                hash = payload;
                return hash.Length == 64;
            }
            catch
            {
                return false;
            }
        }

        private static void WriteCache(string hash)
        {
            try
            {
                File.WriteAllText(CacheFileName, Sign(hash));
            }
            catch
            {
            }
        }

        /// <summary>
        /// Compute and save the SHA256 hash of a DLL to a file (for generating the
        /// release asset uploaded to GitHub).
        /// </summary>
        public static async Task GenerateHashFileAsync(string dllPath, string outputPath)
        {
            using var stream = File.OpenRead(dllPath);
            using var sha = SHA256.Create();
            var hash = Convert.ToHexString(sha.ComputeHash(stream)).ToLower();
            await File.WriteAllTextAsync(outputPath, hash);
        }
    }
}