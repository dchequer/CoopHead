#if !NET35
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace CoopHead.Core.Installer
{
    public static class SteamLibraryLocator
    {
        public const string CupheadAppId = "268910";

        public static string FindCupheadDirectory() => FindCupheadDirectory(PlatformDrivers.Current);

        public static string FindCupheadDirectory(
            IPlatformDriver driver,
            IEnumerable<string>? steamRootsOverride = null,
            string? cupheadDirEnvOverride = null)
        {
            string? envOverride = cupheadDirEnvOverride ?? Environment.GetEnvironmentVariable("CupheadDir");
            if (!string.IsNullOrWhiteSpace(envOverride))
            {
                string normalizedOverride = driver.NormalizeSelection(envOverride);
                if (driver.IsValidCupheadDirectory(normalizedOverride))
                {
                    return normalizedOverride;
                }
            }

            IEnumerable<string> roots = steamRootsOverride ?? driver.GetSteamRootCandidates();
            foreach (string steamPath in roots)
            {
                foreach (string libraryPath in GetLibraryFolders(steamPath))
                {
                    string manifestPath = Path.Combine(libraryPath, "steamapps", $"appmanifest_{CupheadAppId}.acf");
                    if (File.Exists(manifestPath))
                    {
                        string? installDir = ParseAcfValue(File.ReadAllText(manifestPath), "installdir");
                        if (!string.IsNullOrEmpty(installDir))
                        {
                            string fromManifest = Path.Combine(libraryPath, "steamapps", "common", installDir);
                            if (driver.IsValidCupheadDirectory(fromManifest))
                            {
                                return fromManifest;
                            }
                        }
                    }

                    string defaultPath = Path.Combine(libraryPath, "steamapps", "common", "Cuphead");
                    if (driver.IsValidCupheadDirectory(defaultPath))
                    {
                        return defaultPath;
                    }
                }
            }

            foreach (string fallback in driver.GetFallbackGameDirectories())
            {
                if (driver.IsValidCupheadDirectory(fallback))
                {
                    return fallback;
                }
            }

            return string.Empty;
        }

        public static bool IsValidCupheadDirectory(string? path) =>
            IsValidCupheadDirectory(path, PlatformDrivers.Current);

        public static bool IsValidCupheadDirectory(string? path, IPlatformDriver driver) =>
            driver.IsValidCupheadDirectory(path);

        public static List<string> GetLibraryFolders(string steamRoot)
        {
            var libraries = new List<string>();
            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                return libraries;
            }

            StringComparison pathCmp = OperatingSystem.IsLinux()
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;

            string normalizedRoot = Path.GetFullPath(steamRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            libraries.Add(normalizedRoot);

            string vdfPath = Path.Combine(normalizedRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath))
            {
                return libraries;
            }

            foreach (string lib in ParseLibraryFoldersVdf(File.ReadAllText(vdfPath)))
            {
                string full = Path.GetFullPath(lib).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!libraries.Exists(x => string.Equals(x, full, pathCmp)))
                {
                    libraries.Add(full);
                }
            }

            return libraries;
        }

        public static List<string> ParseLibraryFoldersVdf(string vdfContent)
        {
            var results = new List<string>();
            if (string.IsNullOrEmpty(vdfContent))
            {
                return results;
            }

            // Modern Steam VDF: "path" "D:\\Games\\SteamLibrary" or "/home/deck/.local/share/Steam"
            foreach (Match m in Regex.Matches(vdfContent, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
            {
                string raw = m.Groups[1].Value.Replace(@"\\", @"\");
                if (!string.IsNullOrWhiteSpace(raw) && !results.Contains(raw))
                {
                    results.Add(raw);
                }
            }

            // Legacy Steam VDF: "1" "D:\\SteamLibrary" or "1" "/mnt/games/SteamLibrary"
            foreach (Match m in Regex.Matches(vdfContent, "^\\s*\"\\d+\"\\s+\"((?:/|[A-Za-z]:)[^\"]+)\"", RegexOptions.Multiline))
            {
                string raw = m.Groups[1].Value.Replace(@"\\", @"\");
                if (!string.IsNullOrWhiteSpace(raw) && !results.Contains(raw))
                {
                    results.Add(raw);
                }
            }

            return results;
        }

        public static string? ParseAcfValue(string acfContent, string key)
        {
            if (string.IsNullOrEmpty(acfContent) || string.IsNullOrEmpty(key))
            {
                return null;
            }
            Match m = Regex.Match(acfContent, $"\"{Regex.Escape(key)}\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Replace(@"\\", @"\") : null;
        }
    }
}
#endif
