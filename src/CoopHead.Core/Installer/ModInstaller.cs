#if !NET35
#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace CoopHead.Core.Installer
{
    public sealed class InstallStatus
    {
        public bool IsValidGameDirectory { get; set; }
        public bool IsBepInExInstalled { get; set; }
        public bool IsCoopHeadInstalled { get; set; }
        public bool IsGameRunning { get; set; }
        public string InstalledPluginVersion { get; set; } = string.Empty;
    }

    public sealed class ModInstallerPayloads
    {
        public byte[] BepInExZipBytes { get; set; } = Array.Empty<byte>();
        public byte[] CoopHeadPluginDllBytes { get; set; } = Array.Empty<byte>();
        public byte[] CoopHeadCoreDllBytes { get; set; } = Array.Empty<byte>();
    }

    public static class ModInstaller
    {
        private static readonly string[] BepInExRootFiles =
        {
            "winhttp.dll",
            "doorstop_config.ini",
            ".doorstop_version",
            "changelog.txt"
        };

        public static InstallStatus Inspect(string cupheadDir)
        {
            var status = new InstallStatus
            {
                IsValidGameDirectory = SteamLibraryLocator.IsValidCupheadDirectory(cupheadDir),
                IsGameRunning = IsCupheadRunning(cupheadDir)
            };

            if (!status.IsValidGameDirectory)
            {
                return status;
            }

            string winhttp = Path.Combine(cupheadDir, "winhttp.dll");
            string bepCore = Path.Combine(cupheadDir, "BepInEx", "core", "BepInEx.dll");
            status.IsBepInExInstalled = File.Exists(winhttp) && File.Exists(bepCore);

            string pluginDll = Path.Combine(cupheadDir, "BepInEx", "plugins", "CoopHead", "CoopHead.Plugin.dll");
            string coreDll = Path.Combine(cupheadDir, "BepInEx", "plugins", "CoopHead", "CoopHead.Core.dll");
            status.IsCoopHeadInstalled = File.Exists(pluginDll) && File.Exists(coreDll);

            if (status.IsCoopHeadInstalled)
            {
                try
                {
                    AssemblyName name = AssemblyName.GetAssemblyName(pluginDll);
                    status.InstalledPluginVersion = name.Version != null ? name.Version.ToString(3) : "0.1.0";
                }
                catch
                {
                    status.InstalledPluginVersion = "Installed";
                }
            }

            return status;
        }

        public static bool IsCupheadRunning(string? cupheadDir = null)
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("Cuphead");
                if (procs.Length == 0)
                {
                    return false;
                }
                if (string.IsNullOrWhiteSpace(cupheadDir))
                {
                    return true;
                }

                string normalizedDir = Path.GetFullPath(cupheadDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                foreach (Process p in procs)
                {
                    try
                    {
                        string? exePath = p.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(exePath) && exePath.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        // If MainModule is inaccessible, assume it may match.
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        public static void Install(
            string cupheadDir,
            ModInstallerPayloads payloads,
            bool forceReinstallBepInEx,
            Action<int, string>? onProgress = null)
        {
            if (!SteamLibraryLocator.IsValidCupheadDirectory(cupheadDir))
            {
                throw new InvalidOperationException("Selected folder is not a valid Cuphead installation.");
            }
            if (IsCupheadRunning(cupheadDir))
            {
                throw new InvalidOperationException("Cuphead is currently running. Please close the game before installing.");
            }
            if (payloads.CoopHeadPluginDllBytes.Length == 0 || payloads.CoopHeadCoreDllBytes.Length == 0)
            {
                throw new InvalidOperationException("Embedded CoopHead plugin payloads are missing.");
            }

            InstallStatus current = Inspect(cupheadDir);
            if (!current.IsBepInExInstalled || forceReinstallBepInEx)
            {
                if (payloads.BepInExZipBytes.Length == 0)
                {
                    throw new InvalidOperationException("Embedded BepInEx archive is missing.");
                }

                onProgress?.Invoke(20, "Installing BepInEx 5 (x64) mod loader...");
                ExtractBepInExSafely(cupheadDir, payloads.BepInExZipBytes);
            }
            else
            {
                onProgress?.Invoke(45, "BepInEx already detected, keeping existing configuration...");
            }

            onProgress?.Invoke(70, "Copying CoopHead mod assemblies...");
            string pluginDir = Path.Combine(cupheadDir, "BepInEx", "plugins", "CoopHead");
            Directory.CreateDirectory(pluginDir);

            File.WriteAllBytes(Path.Combine(pluginDir, "CoopHead.Plugin.dll"), payloads.CoopHeadPluginDllBytes);
            File.WriteAllBytes(Path.Combine(pluginDir, "CoopHead.Core.dll"), payloads.CoopHeadCoreDllBytes);

            onProgress?.Invoke(100, "CoopHead installed successfully!");
        }

        public static void Uninstall(
            string cupheadDir,
            bool removeBepInEx,
            Action<int, string>? onProgress = null)
        {
            if (string.IsNullOrWhiteSpace(cupheadDir) || !Directory.Exists(cupheadDir))
            {
                throw new InvalidOperationException("Cuphead directory does not exist.");
            }
            if (IsCupheadRunning(cupheadDir))
            {
                throw new InvalidOperationException("Cuphead is currently running. Please close the game before uninstalling.");
            }

            onProgress?.Invoke(35, "Removing CoopHead plugin files...");
            string pluginDir = Path.Combine(cupheadDir, "BepInEx", "plugins", "CoopHead");
            if (Directory.Exists(pluginDir))
            {
                Directory.Delete(pluginDir, recursive: true);
            }

            if (removeBepInEx)
            {
                onProgress?.Invoke(75, "Removing BepInEx loader files...");
                foreach (string rootFile in BepInExRootFiles)
                {
                    string filePath = Path.Combine(cupheadDir, rootFile);
                    if (File.Exists(filePath))
                    {
                        File.Delete(filePath);
                    }
                }

                string bepDir = Path.Combine(cupheadDir, "BepInEx");
                if (Directory.Exists(bepDir))
                {
                    Directory.Delete(bepDir, recursive: true);
                }
            }

            onProgress?.Invoke(100, "CoopHead uninstalled cleanly.");
        }

        private static void ExtractBepInExSafely(string cupheadDir, byte[] zipBytes)
        {
            string fullRoot = Path.GetFullPath(cupheadDir);
            if (!fullRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                fullRoot += Path.DirectorySeparatorChar;
            }

            using var ms = new MemoryStream(zipBytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                string relativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                string destination = Path.GetFullPath(Path.Combine(cupheadDir, relativePath));
                if (!destination.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Unsafe zip entry path: " + entry.FullName);
                }

                string? destDir = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                // Preserve existing BepInEx configuration files on upgrades/reinstalls.
                bool isConfig = relativePath.StartsWith("BepInEx" + Path.DirectorySeparatorChar + "config" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                if (isConfig && File.Exists(destination))
                {
                    continue;
                }

                entry.ExtractToFile(destination, overwrite: true);
            }
        }
    }
}
#endif
