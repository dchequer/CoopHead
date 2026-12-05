using System;
using System.IO;

namespace CoopHead.Core.Installer
{
    /// <summary>
    /// Which releases this PC follows: stable (GitHub "Latest") or beta (newest release including
    /// pre-releases). Stored in %LOCALAPPDATA%\CoopHead\channel.txt so the launcher and the in-game
    /// update check agree. See docs/SYNC_CONTRACT.md (D2, Phase 0).
    /// </summary>
    public static class ReleaseChannel
    {
        public const string Beta = "beta";
        public const string Stable = "stable";
        public const string Alpha = "alpha";

        public static string DataDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CoopHead");

        public static string FilePath => Path.Combine(DataDirectory, "channel.txt");
        public static string AlphaFilePath => Path.Combine(DataDirectory, "alpha.txt");

        /// <summary>True when this PC opted into beta releases (GitHub pre-releases).</summary>
        public static bool IncludeBeta()
        {
            return ReadFlagFile(FilePath, Beta);
        }

        public static void SetIncludeBeta(bool includeBeta)
        {
            Directory.CreateDirectory(DataDirectory);
            File.WriteAllText(FilePath, includeBeta ? Beta : Stable);
        }

        /// <summary>True when this PC opted into manual alpha / feature-branch releases (alpha-*).</summary>
        public static bool IncludeAlpha()
        {
            return ReadFlagFile(AlphaFilePath, Alpha);
        }

        public static void SetIncludeAlpha(bool includeAlpha)
        {
            Directory.CreateDirectory(DataDirectory);
            if (includeAlpha)
            {
                File.WriteAllText(AlphaFilePath, Alpha);
            }
            else if (File.Exists(AlphaFilePath))
            {
                File.Delete(AlphaFilePath);
            }
        }

        private static bool ReadFlagFile(string path, string expected)
        {
            try
            {
                return File.Exists(path)
                    && string.Equals(File.ReadAllText(path).Trim(), expected, StringComparison.OrdinalIgnoreCase);
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
