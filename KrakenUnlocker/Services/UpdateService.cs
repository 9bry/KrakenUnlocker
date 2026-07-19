using System.Net.Http;
using Newtonsoft.Json;

namespace KrakenUnlocker.Services
{
    public static class UpdateService
    {
        public const string CurrentVersion = "1.2";

        private static readonly byte[] _GitHubAllReleases = new byte[] { 0x7C, 0xA8, 0x4C, 0x5D, 0xFA, 0xDD, 0xF1, 0xB5, 0xE9, 0x96, 0x9B, 0xFA, 0x8F, 0x2E, 0x44, 0x28, 0x53, 0x50, 0xF1, 0x06, 0xF7, 0x78, 0x93, 0xA6, 0xE6, 0xB1, 0xCC, 0x09, 0x25, 0xD6, 0x54, 0x1F, 0xDC, 0x15, 0x31, 0x2A, 0x7B, 0x35, 0x67, 0x55, 0x36, 0x1C, 0x30, 0x01, 0x8E, 0x0A, 0x71, 0xA2, 0x53, 0xFC, 0xBB, 0xC7, 0xFE, 0xD0, 0xFC, 0x33, 0x0A, 0x5E, 0x67, 0xE5, 0x26, 0x60, 0xF2, 0x7D, 0x3E, 0x75, 0x41, 0x72, 0xEC, 0x39, 0x72, 0x98, 0xCC, 0x8C, 0xCF, 0x41, 0x6E, 0xE0, 0xBD, 0xCA, 0x61, 0x57, 0x8F, 0x82, 0xEF, 0x23, 0x33, 0xCD, 0x55, 0x7A, 0xD5, 0x7C, 0x08, 0xAA, 0x7D, 0xBA };
        private static string? _allReleasesUrl;

        public enum UpdateSeverity
        {
            None,       // Up to date
            Soft,       // One version behind — premium locked, free works
            Hard        // Two or more versions behind — all features blocked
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

        /// <summary>
        /// Checks GitHub for updates and returns severity based on how far behind the user is.
        /// Soft = 1 version behind, Hard = 2+ versions behind.
        /// </summary>
        public static async Task<UpdateCheckResult> CheckForUpdateAsync()
        {
            try
            {
                Http.DefaultRequestHeaders.Clear();
                Http.DefaultRequestHeaders.Add("User-Agent", "KrakenXboxUnlocker");

                // Get ALL releases to determine how many versions behind
                var allUrl = _allReleasesUrl ??= StringCryptor.Decode(_GitHubAllReleases);
                var json = await Http.GetStringAsync(allUrl);
                var releases = JsonConvert.DeserializeObject<List<GitHubRelease>>(json);

                if (releases == null || releases.Count == 0)
                    return new UpdateCheckResult { Severity = UpdateSeverity.None };

                var current = new Version(CurrentVersion.TrimStart('v').Trim());

                // Filter to valid, non-draft, non-prerelease tags and sort by Version
                GitHubRelease? latest = null;
                var validReleases = new List<(GitHubRelease release, Version version)>();
                foreach (var r in releases)
                {
                    if (r.Draft || r.Prerelease) continue;
                    if (r.TagName == null) continue;
                    if (!Version.TryParse(r.TagName.TrimStart('v').Trim(), out var parsed)) continue;
                    validReleases.Add((r, parsed));
                }

                if (validReleases.Count == 0)
                    return new UpdateCheckResult { Severity = UpdateSeverity.None };

                latest = validReleases.OrderByDescending(x => x.version).First().release;
                var remoteVer = validReleases.OrderByDescending(x => x.version).First().version;

                int cmp = remoteVer.CompareTo(current);
                bool sameVersion = (remoteVer.Major == current.Major && remoteVer.Minor == current.Minor);
                if (cmp <= 0 || sameVersion)
                    return new UpdateCheckResult { Severity = UpdateSeverity.None };

                return new UpdateCheckResult
                {
                    Severity = UpdateSeverity.Hard,
                    LatestRelease = latest,
                    VersionsBehind = 1
                };
            }
            catch
            {
                // Network error or API issue — don't block the user, just skip the update check
                return new UpdateCheckResult { Severity = UpdateSeverity.None };
            }
        }

        // Legacy method kept for compatibility
        public static async Task<GitHubRelease?> GetPendingUpdateAsync()
        {
            var result = await CheckForUpdateAsync();
            return result.LatestRelease;
        }
    }
}