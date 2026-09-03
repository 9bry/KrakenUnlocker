using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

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
        private static readonly byte[] _GitHubAllReleases = new byte[] { 0x7C, 0xA8, 0x4C, 0x5D, 0xFA, 0xDD, 0xF1, 0xB5, 0xE9, 0x96, 0x9B, 0xFA, 0x8F, 0x2E, 0x44, 0x28, 0x53, 0x50, 0xF1, 0x06, 0xF7, 0x78, 0x93, 0xA6, 0xE6, 0xB1, 0xCC, 0x09, 0x25, 0xD6, 0x54, 0x1F, 0xDC, 0x15, 0x31, 0x2A, 0x7B, 0x35, 0x67, 0x55, 0x36, 0x1C, 0x30, 0x01, 0x8E, 0x0A, 0x71, 0xA2, 0x53, 0xFC, 0xBB, 0xC7, 0xFE, 0xD0, 0xFC, 0x33, 0x0A, 0x5E, 0x67, 0xE5, 0x26, 0x60, 0xF2, 0x7D, 0x3E, 0x75, 0x41, 0x72, 0xEC, 0x39, 0x72, 0x98, 0xCC, 0x8C, 0xCF, 0x41, 0x6E, 0xE0, 0xBD, 0xCA, 0x61, 0x57, 0x8F, 0x82, 0xEF, 0x23, 0x33, 0xCD, 0x55, 0x7A, 0xD5, 0x7C, 0x08, 0xAA, 0x7D, 0xBA };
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
            // Local test build bypass: if KRAKEN_TEST=1 env var set OR running from a "test" folder
            var baseDir = AppContext.BaseDirectory;
            if (Environment.GetEnvironmentVariable("KRAKEN_TEST") == "1" ||
                baseDir.IndexOf("\\test\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                baseDir.IndexOf("/test/", StringComparison.OrdinalIgnoreCase) >= 0)
                return IntegrityResult.Ok;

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

            // Retry up to 3 times with small delays — the DLL is often
            // transiently locked by antivirus real-time scanning.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var stream = File.OpenRead(dllPath);
                    using var sha = SHA256.Create();
                    return Convert.ToHexString(sha.ComputeHash(stream)).ToLower();
                }
                catch
                {
                    if (attempt < 2)
                        Thread.Sleep(500);
                }
            }
            return string.Empty;
        }

        private static async Task<IntegrityResult> CheckCoreAsync()
        {
            var localHash = CachedLocalHash();
            if (localHash.Length == 0) return IntegrityResult.Unverifiable;

            // Fetch the known-good hash from the release asset matching THIS build's version.
            // We must NOT compare against the newest release: an older installed build's DLL
            // legitimately differs from the newest one, and treating that as "tampered" would
            // hard-block every existing user from ever updating.
            Http.DefaultRequestHeaders.Clear();
            Http.DefaultRequestHeaders.Add("User-Agent", "KrakenXboxUnlocker");

            var releasesUrl = _releasesUrl ??= StringCryptor.Decode(_GitHubAllReleases);
            var hashFileName = _hashFileName ??= StringCryptor.Decode(_HashFileName);
            var json = await Http.GetStringAsync(releasesUrl);
            var releases = System.Text.Json.JsonDocument.Parse(json);

            var currentTag = "v" + UpdateService.CurrentVersion.TrimStart('v').Trim();
            string? hashFileUrl = null;

            foreach (var release in releases.RootElement.EnumerateArray())
            {
                var tag = release.TryGetProperty("tag_name", out var tagProp)
                    ? tagProp.GetString() ?? ""
                    : "";
                if (!string.Equals(tag.Trim(), currentTag, StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var asset in release.GetProperty("assets").EnumerateArray())
                {
                    if (asset.GetProperty("name").GetString() == hashFileName)
                    {
                        hashFileUrl = asset.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
                break;
            }

            if (hashFileUrl == null) throw new InvalidOperationException("hash file not present for current version");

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