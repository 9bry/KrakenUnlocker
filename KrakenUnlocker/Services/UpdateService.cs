using System.Net.Http;
using System.Text;
using Newtonsoft.Json;

namespace KrakenUnlocker.Services
{
    public static class UpdateService
    {
        public const string CurrentVersion = "1.10.1";

        private static readonly byte[] _GitHubAllReleases = new byte[] { 0x7C, 0xA8, 0x4C, 0x5D, 0xFA, 0xDD, 0xF1, 0xB5, 0xE9, 0x96, 0x9B, 0xFA, 0x8F, 0x2E, 0x44, 0x28, 0x53, 0x50, 0xF1, 0x06, 0xF7, 0x78, 0x93, 0xA6, 0xE6, 0xB1, 0xCC, 0x09, 0x25, 0xD6, 0x54, 0x1F, 0xDC, 0x15, 0x31, 0x2A, 0x7B, 0x35, 0x67, 0x55, 0x36, 0x1C, 0x30, 0x01, 0x8E, 0x0A, 0x71, 0xA2, 0x53, 0xFC, 0xBB, 0xC7, 0xFE, 0xD0, 0xFC, 0x33, 0x0A, 0x5E, 0x67, 0xE5, 0x26, 0x60, 0xF2, 0x7D, 0x3E, 0x75, 0x41, 0x72, 0xEC, 0x39, 0x72, 0x98, 0xCC, 0x8C, 0xCF, 0x41, 0x6E, 0xE0, 0xBD, 0xCA, 0x61, 0x57, 0x8F, 0x82, 0xEF, 0x23, 0x33, 0xCD, 0x55, 0x7A, 0xD5, 0x7C, 0x08, 0xAA, 0x7D, 0xBA };
        private static string? _allReleasesUrl;

        public enum UpdateSeverity
        {
            None,
            Soft,
            Hard
        }

        public class UpdateCheckResult
        {
            public UpdateSeverity Severity { get; init; } = UpdateSeverity.None;
            public GitHubRelease? LatestRelease { get; init; }
            public int VersionsBehind { get; init; }
        }

        private static readonly HttpClient Http = new()
        {
            Timeout = TimeSpan.FromSeconds(10)
        };

        private static void Log(string message)
        {
            try
            {
                var path = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(), "kraken_update.log");
                var line = $"[{DateTime.Now:HH:mm:ss}] {message}\n";
                System.IO.File.AppendAllText(path, line, Encoding.UTF8);
            }
            catch { }
        }

        public static async Task<UpdateCheckResult> CheckForUpdateAsync()
        {
            try
            {
                var currentTrimmed = CurrentVersion.TrimStart('v').Trim();
                Log($"Current version: '{currentTrimmed}'");

                Http.DefaultRequestHeaders.Clear();
                Http.DefaultRequestHeaders.Add("User-Agent", "KrakenXboxUnlocker");

                var allUrl = _allReleasesUrl ??= StringCryptor.Decode(_GitHubAllReleases);
                Log($"Fetching: {allUrl}");

                var json = await Http.GetStringAsync(allUrl);
                var releases = JsonConvert.DeserializeObject<List<GitHubRelease>>(json);

                if (releases == null || releases.Count == 0)
                {
                    Log("No releases found — returning None");
                    return new UpdateCheckResult { Severity = UpdateSeverity.None };
                }

                Log($"Found {releases.Count} releases");

                GitHubRelease? bestRelease = null;
                Version? bestVersion = null;
                string bestTag = "";

                foreach (var r in releases)
                {
                    if (r.Draft || r.Prerelease)
                    {
                        Log($"  Skipping: {r.TagName} (draft={r.Draft}, pre={r.Prerelease})");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(r.TagName))
                    {
                        Log($"  Skipping: empty tag");
                        continue;
                    }

                    var tag = r.TagName.TrimStart('v').Trim();
                    Log($"  Checking tag: '{r.TagName}' → trimmed: '{tag}'");

                    // First: exact string match — if same version, skip
                    if (string.Equals(tag, currentTrimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        Log($"  Exact match with current version — skipping");
                        continue;
                    }

                    if (Version.TryParse(tag, out var parsed))
                    {
                        Log($"  Parsed: {parsed}");
                        if (bestVersion == null || parsed > bestVersion)
                        {
                            bestVersion = parsed;
                            bestRelease = r;
                            bestTag = tag;
                            Log($"  New best: {tag} (v{parsed})");
                        }
                    }
                    else
                    {
                        Log($"  Failed to parse as Version: '{tag}'");
                    }
                }

                if (bestVersion == null)
                {
                    Log("No valid version found — returning None");
                    return new UpdateCheckResult { Severity = UpdateSeverity.None };
                }

                Log($"Best remote version: {bestVersion} (tag='{bestTag}')");

                if (!Version.TryParse(currentTrimmed, out var currentVersion))
                {
                    Log("Failed to parse current version — returning None");
                    return new UpdateCheckResult { Severity = UpdateSeverity.None };
                }

                Log($"Comparing: remote={bestVersion} vs current={currentVersion}");

                // Check: same major+minor = same generation = up to date
                if (bestVersion.Major == currentVersion.Major && bestVersion.Minor == currentVersion.Minor)
                {
                    Log($"Same major.minor — returning None");
                    return new UpdateCheckResult { Severity = UpdateSeverity.None };
                }

                // Check: remote is older or equal = up to date
                if (bestVersion.CompareTo(currentVersion) <= 0)
                {
                    Log($"Remote <= current — returning None");
                    return new UpdateCheckResult { Severity = UpdateSeverity.None };
                }

                // Remote is genuinely newer — determine severity
                var versionsBehind = (bestVersion.Major - currentVersion.Major) * 100
                                   + (bestVersion.Minor - currentVersion.Minor);

                Log($"UPDATE AVAILABLE: {currentTrimmed} → {bestTag} (severity=Hard, behind={versionsBehind})");

                return new UpdateCheckResult
                {
                    Severity = UpdateSeverity.Hard,
                    LatestRelease = bestRelease,
                    VersionsBehind = versionsBehind
                };
            }
            catch (Exception ex)
            {
                Log($"Exception: {ex.Message} — returning None");
                return new UpdateCheckResult { Severity = UpdateSeverity.None };
            }
        }

        public static async Task<GitHubRelease?> GetPendingUpdateAsync()
        {
            var result = await CheckForUpdateAsync();
            return result.LatestRelease;
        }
    }
}
