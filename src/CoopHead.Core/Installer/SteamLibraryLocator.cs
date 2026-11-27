#if !NET35
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CoopHead.Core.Installer
{
    public static class SteamLibraryLocator
    {
        public const string CupheadAppId = "268910";

        public static string FindCupheadDirectory()
        {
            foreach (string steamPath in GetSteamRootCandidates())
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
                            if (IsValidCupheadDirectory(fromManifest))
                            {
                                return fromManifest;
                            }
                        }
                    }

                    string defaultPath = Path.Combine(libraryPath, "steamapps", "common", "Cuphead");
                    if (IsValidCupheadDirectory(defaultPath))
                    {
                        return defaultPath;
                    }
                }
            }

            foreach (string fallback in new[]
            {
                @"C:\Program Files (x86)\Steam\steamapps\common\Cuphead",
                @"C:\Program Files\Steam\steamapps\common\Cuphead",
                @"D:\SteamLibrary\steamapps\common\Cuphead",
                @"D:\Games\SteamLibrary\steamapps\common\Cuphead",
                @"E:\SteamLibrary\steamapps\common\Cuphead"
            })
            {
                if (IsValidCupheadDirectory(fallback))
                {
                    return fallback;
                }
            }

            return string.Empty;
        }

        public static bool IsValidCupheadDirectory(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                return false;
            }

            string exe = Path.Combine(path, "Cuphead.exe");
            string managedAsm = Path.Combine(path, "Cuphead_Data", "Managed", "Assembly-CSharp.dll");
            return File.Exists(exe) && File.Exists(managedAsm);
        }

        public static List<string> GetLibraryFolders(string steamRoot)
        {
            var libraries = new List<string>();
            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                return libraries;
            }

            string normalizedRoot = Path.GetFullPath(steamRoot);
            libraries.Add(normalizedRoot);

            string vdfPath = Path.Combine(normalizedRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath))
            {
                return libraries;
            }

            foreach (string lib in ParseLibraryFoldersVdf(File.ReadAllText(vdfPath)))
            {
                string full = Path.GetFullPath(lib);
                if (!libraries.Exists(x => string.Equals(x, full, StringComparison.OrdinalIgnoreCase)))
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

            // Modern Steam VDF: "path" "D:\\Games\\SteamLibrary"
            foreach (Match m in Regex.Matches(vdfContent, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
            {
                string raw = m.Groups[1].Value.Replace(@"\\", @"\");
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    results.Add(raw);
                }
            }

            // Legacy Steam VDF: "1" "D:\\SteamLibrary"
            foreach (Match m in Regex.Matches(vdfContent, "^\\s*\"\\d+\"\\s+\"([A-Za-z]:[^\"]+)\"", RegexOptions.Multiline))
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

        private static IEnumerable<string> GetSteamRootCandidates()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                foreach (string? reg in new[]
                {
                    ReadRegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                    ReadRegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamExe") is string exe ? Path.GetDirectoryName(exe) : null,
                    ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                    ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath")
                })
                {
                    if (!string.IsNullOrWhiteSpace(reg) && Directory.Exists(reg) && seen.Add(reg))
                    {
                        yield return reg;
                    }
                }
            }
        }

        private static string? ReadRegistryString(RegistryKey hive, string subKey, string valueName)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return null;
            }
            try
            {
                using RegistryKey? key = hive.OpenSubKey(subKey);
                return key?.GetValue(valueName) as string;
            }
            catch
            {
                return null;
            }
        }
    }
}
#endif
