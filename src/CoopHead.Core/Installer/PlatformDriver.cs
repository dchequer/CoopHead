#if !NET35
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CoopHead.Core.Installer
{
    public enum CupheadPlatform
    {
        Windows,
        MacOS,
        LinuxProton
    }

    public sealed class BepInExPackageSpec
    {
        public string Version { get; init; } = string.Empty;
        public string ArchiveName { get; init; } = string.Empty;
        public string DownloadUrl { get; init; } = string.Empty;
        public string ExpectedSha256 { get; init; } = string.Empty;
        public long ExpectedSize { get; init; }
        public string DisplayLabel { get; init; } = string.Empty;
    }

    public interface IPlatformDriver
    {
        CupheadPlatform Platform { get; }
        string PlatformDisplayName { get; }
        BepInExPackageSpec BepInExSpec { get; }
        string LauncherAssetName { get; }
        IReadOnlyList<string> BepInExRootFiles { get; }
        bool SupportsTwinTest { get; }
        bool SupportsDirectInGameLauncherHandoff { get; }

        string NormalizeSelection(string selectedPath);
        bool IsValidCupheadDirectory(string? path);
        IReadOnlyList<string> GetSteamRootCandidates(string? homeDirectory = null);
        IReadOnlyList<string> GetFallbackGameDirectories();
        bool IsBepInExInstalled(string cupheadDir);
        bool IsCupheadRunning(string? cupheadDir = null);
        void PostExtractBepInEx(string cupheadDir);
        string? ResolvePluginDataDirectory(string? cupheadDir);
        string? GetSteamLaunchOption(string? cupheadDir);
    }

    public static class PlatformDrivers
    {
        public static readonly BepInExPackageSpec WindowsBepInEx = new BepInExPackageSpec
        {
            Version = PluginUpdater.BepInExVersion,
            ArchiveName = PluginUpdater.BepInExWinX64ArchiveName,
            DownloadUrl = PluginUpdater.BepInExWinX64Url,
            ExpectedSha256 = PluginUpdater.BepInExWinX64Sha256,
            ExpectedSize = PluginUpdater.BepInExWinX64Size,
            DisplayLabel = "BepInEx 5 (x64)"
        };

        public static readonly BepInExPackageSpec MacOSBepInEx = new BepInExPackageSpec
        {
            Version = PluginUpdater.BepInExVersion,
            ArchiveName = PluginUpdater.BepInExMacOsUniversalArchiveName,
            DownloadUrl = PluginUpdater.BepInExMacOsUniversalUrl,
            ExpectedSha256 = PluginUpdater.BepInExMacOsUniversalSha256,
            ExpectedSize = 0,
            DisplayLabel = "BepInEx 5 (Universal)"
        };

        public static readonly BepInExPackageSpec LinuxProtonBepInEx = new BepInExPackageSpec
        {
            Version = PluginUpdater.BepInExVersion,
            ArchiveName = PluginUpdater.BepInExWinX64ArchiveName,
            DownloadUrl = PluginUpdater.BepInExWinX64Url,
            ExpectedSha256 = PluginUpdater.BepInExWinX64Sha256,
            ExpectedSize = PluginUpdater.BepInExWinX64Size,
            DisplayLabel = "BepInEx 5 (Proton x64)"
        };

        public static IPlatformDriver Windows { get; } = new WindowsPlatformDriver();
        public static IPlatformDriver MacOS { get; } = new MacOSPlatformDriver();
        public static IPlatformDriver LinuxProton { get; } = new LinuxProtonPlatformDriver();

        public static IPlatformDriver Current
        {
            get
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                {
                    return MacOS;
                }
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    return LinuxProton;
                }
                return Windows;
            }
        }

        public static IPlatformDriver For(CupheadPlatform platform) => platform switch
        {
            CupheadPlatform.Windows => Windows,
            CupheadPlatform.MacOS => MacOS,
            CupheadPlatform.LinuxProton => LinuxProton,
            _ => throw new ArgumentOutOfRangeException(nameof(platform), platform, null)
        };
    }

    internal static class PlatformProcessScanner
    {
        public static bool IsProcessRunning(string processName, Func<string, bool> matchesCommandOrExe, string? expectedPrefix, StringComparison comparison)
        {
            try
            {
                Process[] procs = Process.GetProcessesByName(processName);
                foreach (Process p in procs)
                {
                    try
                    {
                        string? exePath = p.MainModule?.FileName;
                        if (string.IsNullOrEmpty(expectedPrefix))
                        {
                            return true;
                        }
                        if (!string.IsNullOrEmpty(exePath) && exePath.StartsWith(expectedPrefix, comparison))
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        if (string.IsNullOrEmpty(expectedPrefix))
                        {
                            return true;
                        }
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch
            {
                // Fall through to Unix process scan when needed.
            }

            if (OperatingSystem.IsLinux())
            {
                return IsLinuxProcRunning(matchesCommandOrExe, expectedPrefix, comparison);
            }

            if (OperatingSystem.IsMacOS())
            {
                return IsMacPsRunning(matchesCommandOrExe, expectedPrefix, comparison);
            }

            return false;
        }

        private static bool IsLinuxProcRunning(Func<string, bool> matchesCommandOrExe, string? expectedPrefix, StringComparison comparison)
        {
            try
            {
                foreach (string procDir in Directory.EnumerateDirectories("/proc"))
                {
                    string pidName = Path.GetFileName(procDir);
                    if (!int.TryParse(pidName, out _))
                    {
                        continue;
                    }
                    string cmdlinePath = Path.Combine(procDir, "cmdline");
                    if (!File.Exists(cmdlinePath))
                    {
                        continue;
                    }
                    string cmd = File.ReadAllText(cmdlinePath).Replace('\0', ' ');
                    if (string.IsNullOrWhiteSpace(cmd) || !matchesCommandOrExe(cmd))
                    {
                        continue;
                    }
                    if (string.IsNullOrEmpty(expectedPrefix) || cmd.Contains(expectedPrefix, comparison))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Best effort.
            }
            return false;
        }

        private static bool IsMacPsRunning(Func<string, bool> matchesCommandOrExe, string? expectedPrefix, StringComparison comparison)
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo("/bin/ps", "-axo args=")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (proc == null)
                {
                    return false;
                }
                string output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(2000);
                foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmed = line.Trim();
                    if (!matchesCommandOrExe(trimmed))
                    {
                        continue;
                    }
                    if (string.IsNullOrEmpty(expectedPrefix) || trimmed.Contains(expectedPrefix, comparison))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Best effort.
            }
            return false;
        }
    }

    internal sealed class WindowsPlatformDriver : IPlatformDriver
    {
        private static readonly string[] RootFiles =
        {
            "winhttp.dll",
            "doorstop_config.ini",
            ".doorstop_version",
            "changelog.txt"
        };

        private static readonly string[] Fallbacks =
        {
            @"C:\Program Files (x86)\Steam\steamapps\common\Cuphead",
            @"C:\Program Files\Steam\steamapps\common\Cuphead",
            @"D:\SteamLibrary\steamapps\common\Cuphead",
            @"D:\Games\SteamLibrary\steamapps\common\Cuphead",
            @"E:\SteamLibrary\steamapps\common\Cuphead"
        };

        public CupheadPlatform Platform => CupheadPlatform.Windows;
        public string PlatformDisplayName => "Windows";
        public BepInExPackageSpec BepInExSpec => PlatformDrivers.WindowsBepInEx;
        public string LauncherAssetName => PluginUpdater.InstallerFileName;
        public IReadOnlyList<string> BepInExRootFiles => RootFiles;
        public bool SupportsTwinTest => true;
        public bool SupportsDirectInGameLauncherHandoff => true;

        public string NormalizeSelection(string selectedPath)
        {
            string trimmed = selectedPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(Path.GetFileName(trimmed), "Cuphead.exe", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetDirectoryName(trimmed) ?? trimmed;
            }
            return trimmed;
        }

        public bool IsValidCupheadDirectory(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                return false;
            }
            string exe = Path.Combine(path, "Cuphead.exe");
            string managedAsm = Path.Combine(path, "Cuphead_Data", "Managed", "Assembly-CSharp.dll");
            return File.Exists(exe) && File.Exists(managedAsm);
        }

        public IReadOnlyList<string> GetSteamRootCandidates(string? homeDirectory = null)
        {
            var results = new List<string>();
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return results;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
                    results.Add(reg);
                }
            }
            return results;
        }

        public IReadOnlyList<string> GetFallbackGameDirectories() => Fallbacks;

        public bool IsBepInExInstalled(string cupheadDir)
        {
            string winhttp = Path.Combine(cupheadDir, "winhttp.dll");
            string bepCore = Path.Combine(cupheadDir, "BepInEx", "core", "BepInEx.dll");
            return File.Exists(winhttp) && File.Exists(bepCore);
        }

        public bool IsCupheadRunning(string? cupheadDir = null)
        {
            string? prefix = string.IsNullOrWhiteSpace(cupheadDir)
                ? null
                : Path.GetFullPath(cupheadDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return PlatformProcessScanner.IsProcessRunning(
                "Cuphead",
                cmd => cmd.Contains("Cuphead.exe", StringComparison.OrdinalIgnoreCase),
                prefix,
                StringComparison.OrdinalIgnoreCase);
        }

        public void PostExtractBepInEx(string cupheadDir)
        {
        }

        public string? ResolvePluginDataDirectory(string? cupheadDir) => ReleaseChannel.DataDirectory;

        public string? GetSteamLaunchOption(string? cupheadDir) => null;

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

    internal sealed class MacOSPlatformDriver : IPlatformDriver
    {
        private static readonly string[] RootFiles =
        {
            "run_bepinex.sh",
            "libdoorstop.dylib",
            ".doorstop_version",
            "changelog.txt",
            "doorstop_config.ini",
            "winhttp.dll"
        };

        private static readonly string[] Fallbacks =
        {
            "/Applications/Cuphead"
        };

        public CupheadPlatform Platform => CupheadPlatform.MacOS;
        public string PlatformDisplayName => "macOS";
        public BepInExPackageSpec BepInExSpec => PlatformDrivers.MacOSBepInEx;
        public string LauncherAssetName => PluginUpdater.MacLauncherZipFileName;
        public IReadOnlyList<string> BepInExRootFiles => RootFiles;
        public bool SupportsTwinTest => true;
        public bool SupportsDirectInGameLauncherHandoff => true;

        public string NormalizeSelection(string selectedPath)
        {
            string trimmed = selectedPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(Path.GetFileName(trimmed), "Cuphead.app", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetDirectoryName(trimmed) ?? trimmed;
            }
            return trimmed;
        }

        public bool IsValidCupheadDirectory(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                return false;
            }
            string managedAsm = Path.Combine(path, "Cuphead.app", "Contents", "Resources", "Data", "Managed", "Assembly-CSharp.dll");
            return File.Exists(managedAsm);
        }

        public IReadOnlyList<string> GetSteamRootCandidates(string? homeDirectory = null)
        {
            string home = string.IsNullOrWhiteSpace(homeDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : homeDirectory;
            if (string.IsNullOrWhiteSpace(home))
            {
                return Array.Empty<string>();
            }
            string steam = Path.Combine(home, "Library", "Application Support", "Steam");
            return Directory.Exists(steam) ? new[] { steam } : Array.Empty<string>();
        }

        public IReadOnlyList<string> GetFallbackGameDirectories() => Fallbacks;

        public bool IsBepInExInstalled(string cupheadDir)
        {
            string runScript = Path.Combine(cupheadDir, "run_bepinex.sh");
            string doorstop = Path.Combine(cupheadDir, "libdoorstop.dylib");
            string bepCore = Path.Combine(cupheadDir, "BepInEx", "core", "BepInEx.dll");
            return File.Exists(runScript) && File.Exists(doorstop) && File.Exists(bepCore);
        }

        public bool IsCupheadRunning(string? cupheadDir = null)
        {
            string? prefix = string.IsNullOrWhiteSpace(cupheadDir)
                ? null
                : Path.GetFullPath(cupheadDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return PlatformProcessScanner.IsProcessRunning(
                "Cuphead",
                cmd => cmd.Contains("Cuphead.app/Contents/MacOS/", StringComparison.OrdinalIgnoreCase),
                prefix,
                StringComparison.OrdinalIgnoreCase);
        }

        public void PostExtractBepInEx(string cupheadDir)
        {
            string scriptPath = Path.Combine(cupheadDir, "run_bepinex.sh");
            if (!File.Exists(scriptPath))
            {
                throw new InvalidDataException("BepInEx archive did not contain run_bepinex.sh.");
            }

            string content = File.ReadAllText(scriptPath);
            var regex = new Regex("^executable_name=\".*\"", RegexOptions.Multiline);
            if (!regex.IsMatch(content))
            {
                throw new InvalidDataException("Could not configure executable_name inside run_bepinex.sh.");
            }
            string updated = regex.Replace(content, "executable_name=\"Cuphead.app\"");
            File.WriteAllText(scriptPath, updated);

            if (!OperatingSystem.IsWindows())
            {
#pragma warning disable CA1416 // Guarded by !OperatingSystem.IsWindows()
                File.SetUnixFileMode(
                    scriptPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
#pragma warning restore CA1416
            }

            if (OperatingSystem.IsMacOS())
            {
                foreach (string target in new[]
                {
                    scriptPath,
                    Path.Combine(cupheadDir, "libdoorstop.dylib"),
                    Path.Combine(cupheadDir, "BepInEx")
                })
                {
                    if (!File.Exists(target) && !Directory.Exists(target))
                    {
                        continue;
                    }
                    try
                    {
                        using var proc = Process.Start(new ProcessStartInfo("/usr/bin/xattr")
                        {
                            ArgumentList = { "-dr", "com.apple.quarantine", target },
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                        proc?.WaitForExit(3000);
                    }
                    catch
                    {
                        // Best-effort quarantine cleanup.
                    }
                }
            }
        }

        public string? ResolvePluginDataDirectory(string? cupheadDir) => ReleaseChannel.DataDirectory;

        public string? GetSteamLaunchOption(string? cupheadDir)
        {
            if (string.IsNullOrWhiteSpace(cupheadDir))
            {
                return null;
            }
            return $"\"{Path.Combine(cupheadDir, "run_bepinex.sh")}\" %command%";
        }
    }

    internal sealed class LinuxProtonPlatformDriver : IPlatformDriver
    {
        private static readonly string[] RootFiles =
        {
            "winhttp.dll",
            "doorstop_config.ini",
            ".doorstop_version",
            "changelog.txt"
        };

        public CupheadPlatform Platform => CupheadPlatform.LinuxProton;
        public string PlatformDisplayName => "Linux (Proton)";
        public BepInExPackageSpec BepInExSpec => PlatformDrivers.LinuxProtonBepInEx;
        public string LauncherAssetName => PluginUpdater.LinuxAppImageFileName;
        public IReadOnlyList<string> BepInExRootFiles => RootFiles;
        public bool SupportsTwinTest => false;
        public bool SupportsDirectInGameLauncherHandoff => false;

        public string NormalizeSelection(string selectedPath)
        {
            string trimmed = selectedPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(Path.GetFileName(trimmed), "Cuphead.exe", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetDirectoryName(trimmed) ?? trimmed;
            }
            return trimmed;
        }

        public bool IsValidCupheadDirectory(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                return false;
            }
            string exe = Path.Combine(path, "Cuphead.exe");
            string managedAsm = Path.Combine(path, "Cuphead_Data", "Managed", "Assembly-CSharp.dll");
            return File.Exists(exe) && File.Exists(managedAsm);
        }

        public IReadOnlyList<string> GetSteamRootCandidates(string? homeDirectory = null)
        {
            string home = string.IsNullOrWhiteSpace(homeDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : homeDirectory;
            if (string.IsNullOrWhiteSpace(home))
            {
                return Array.Empty<string>();
            }

            string[] candidates =
            {
                Path.Combine(home, ".local", "share", "Steam"),
                Path.Combine(home, ".steam", "steam"),
                Path.Combine(home, ".steam", "root"),
                Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
                Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".steam", "steam")
            };

            var results = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string candidate in candidates)
            {
                if (!Directory.Exists(candidate))
                {
                    continue;
                }
                string full = Path.GetFullPath(candidate);
                if (seen.Add(full))
                {
                    results.Add(full);
                }
            }
            return results;
        }

        public IReadOnlyList<string> GetFallbackGameDirectories() => Array.Empty<string>();

        public bool IsBepInExInstalled(string cupheadDir)
        {
            string winhttp = Path.Combine(cupheadDir, "winhttp.dll");
            string bepCore = Path.Combine(cupheadDir, "BepInEx", "core", "BepInEx.dll");
            return File.Exists(winhttp) && File.Exists(bepCore);
        }

        public bool IsCupheadRunning(string? cupheadDir = null)
        {
            string? prefix = string.IsNullOrWhiteSpace(cupheadDir)
                ? null
                : Path.GetFullPath(cupheadDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return PlatformProcessScanner.IsProcessRunning(
                "Cuphead.exe",
                cmd => cmd.Contains("Cuphead.exe", StringComparison.OrdinalIgnoreCase),
                prefix,
                StringComparison.OrdinalIgnoreCase);
        }

        public void PostExtractBepInEx(string cupheadDir)
        {
        }

        public string? ResolvePluginDataDirectory(string? cupheadDir)
        {
            if (string.IsNullOrWhiteSpace(cupheadDir))
            {
                return null;
            }

            // Typical Proton layout: <library>/steamapps/common/Cuphead -> <library>/steamapps/compatdata/268910/pfx/...
            DirectoryInfo? cursor = new DirectoryInfo(cupheadDir);
            while (cursor != null)
            {
                if (string.Equals(cursor.Name, "steamapps", StringComparison.OrdinalIgnoreCase))
                {
                    string pfx = Path.Combine(cursor.FullName, "compatdata", SteamLibraryLocator.CupheadAppId, "pfx");
                    if (Directory.Exists(pfx))
                    {
                        return Path.Combine(pfx, "drive_c", "users", "steamuser", "AppData", "Local", "CoopHead");
                    }
                    return null;
                }
                cursor = cursor.Parent;
            }
            return null;
        }

        public string? GetSteamLaunchOption(string? cupheadDir) =>
            "WINEDLLOVERRIDES=\"winhttp=n,b\" %command%";
    }
}
#endif
