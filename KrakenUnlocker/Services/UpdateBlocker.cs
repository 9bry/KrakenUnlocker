using System.Windows;
using KrakenUnlocker.Views.Windows;

namespace KrakenUnlocker.Services
{
    /// <summary>
    /// Controls update enforcement gates.
    ///
    /// IsUpdatePending = true  → 1 version behind: premium locked, free features work
    /// IsHardBlocked   = true  → 2+ versions behind: ALL features locked, app unusable
    /// </summary>
    public static class UpdateBlocker
    {
        public static bool IsUpdatePending { get; set; } = false;
        public static bool IsHardBlocked { get; set; } = false;

        private static GitHubRelease? _cachedRelease;

        public static void SetHardBlocked(GitHubRelease? release)
        {
            IsHardBlocked = true;
            _cachedRelease = release;
        }

        /// <summary>
        /// Forces the locked update window in front of the user.
        /// Call this whenever a blocked action is attempted.
        /// </summary>
        public static void ForceUpdateWindow()
        {
            if (!IsHardBlocked) return;

            var win = new UpdateWindow(_cachedRelease, hardBlock: true);
            win.ShowDialog();
        }

        /// <summary>
        /// Returns true if the action should be blocked.
        /// </summary>
        public static bool IsBlocked(bool premiumRequired)
        {
            if (IsHardBlocked) return true;
            if (premiumRequired && IsUpdatePending) return true;
            return false;
        }

        public static string GetBlockMessage(bool premiumRequired)
        {
            if (IsHardBlocked)
                return "Your version is OUTDATED. Download the latest from github.com/9bry/KrakenUnlocker";
            if (premiumRequired && IsUpdatePending)
                return "Please update Kraken to use premium features.";
            return "";
        }
    }
}
