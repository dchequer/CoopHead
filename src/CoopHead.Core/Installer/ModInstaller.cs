#if !NET35
#nullable enable
using System;
using System.Collections.Generic;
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
        /// <summary>Manifest of the release build last installed (null when unknown or the bundled build).</summary>
        public UpdateManifest? InstalledManifest { get; set; }
    }

    public sealed class ModInstallerPayloads
    {
        public byte[] BepInExZipBytes { get; set; } = Array.Empty<byte>();
        public byte[] CoopHeadPluginDllBytes { get; set; } = Array.Empty<byte>();
        public byte[] CoopHeadCoreDllBytes { get; set; } = Array.Empty<byte>();
    }

    public static class ModInstaller
    {
        public const string InstalledManifestFileName = "coophead-installed.json";

        private static readonly string[] BepInExRootFiles =
        {
            "winhttp.dll",
            "doorstop_config.ini",
            ".doorstop_version",
            "changelog.txt"
        };

        public static string GetPluginDirectory(string cupheadDir) =>
            Path.Combine(cupheadDir, "BepInEx", "plugins", "CoopHead");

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

            string pluginDll = Path.Combine(GetPluginDirectory(cupheadDir), "CoopHead.Plugin.dll");
            string coreDll = Path.Combine(GetPluginDirectory(cupheadDir), "CoopHead.Core.dll");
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

                status.InstalledManifest = ReadInstalledManifest(cupheadDir);
                if (status.InstalledManifest != null)
                {
                    status.InstalledPluginVersion = status.InstalledManifest.Version;
                }
            }

            return status;
        }

        public static UpdateManifest? ReadInstalledManifest(string cupheadDir)
        {
            string path = Path.Combine(GetPluginDirectory(cupheadDir), InstalledManifestFileName);
            if (!File.Exists(path))
            {
                return null;
            }
            try
            {
                return PluginUpdater.ParseManifest(File.ReadAllText(path));
            }
            catch
            {
                return null;
            }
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

        /// <summary>Installs BepInEx (if needed) and the plugin build bundled inside the installer exe.</summary>
        public static void Install(
            string cupheadDir,
            ModInstallerPayloads payloads,
            bool forceReinstallBepInEx,
            Action<int, string>? onProgress = null)
        {
            if (payloads.CoopHeadPluginDllBytes.Length == 0 || payloads.CoopHeadCoreDllBytes.Length == 0)
            {
                throw new InvalidOperationException("Embedded CoopHead plugin payloads are missing.");
            }

            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["CoopHead.Plugin.dll"] = payloads.CoopHeadPluginDllBytes,
                ["CoopHead.Core.dll"] = payloads.CoopHeadCoreDllBytes
            };
            Install(cupheadDir, payloads.BepInExZipBytes, files, manifest: null, forceReinstallBepInEx, onProgress);
        }

        /// <summary>
        /// Installs BepInEx (if needed) and the given plugin files. When <paramref name="manifest"/> is
        /// provided (a downloaded release), it is recorded so the installer knows which build is installed.
        /// </summary>
        public static void Install(
            string cupheadDir,
            byte[] bepInExZipBytes,
            IDictionary<string, byte[]> pluginFiles,
            UpdateManifest? manifest,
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
            foreach (string required in PluginUpdater.RequiredFiles)
            {
                if (!pluginFiles.TryGetValue(required, out byte[]? bytes) || bytes.Length == 0)
                {
                    throw new InvalidOperationException("CoopHead plugin payload is missing " + required + ".");
                }
            }
            foreach (string name in pluginFiles.Keys)
            {
                if (!PluginUpdater.IsSafeFileName(name))
                {
                    throw new InvalidOperationException("Unsafe plugin file name: " + name);
                }
            }

            InstallStatus current = Inspect(cupheadDir);
            if (!current.IsBepInExInstalled || forceReinstallBepInEx)
            {
                if (bepInExZipBytes.Length == 0)
                {
                    throw new InvalidOperationException("Embedded BepInEx archive is missing.");
                }

                onProgress?.Invoke(20, "Installing BepInEx 5 (x64) mod loader...");
                ExtractBepInExSafely(cupheadDir, bepInExZipBytes);
            }
            else
            {
                onProgress?.Invoke(45, "BepInEx already detected, keeping existing configuration...");
            }

            onProgress?.Invoke(70, "Copying CoopHead mod assemblies...");
            string pluginDir = GetPluginDirectory(cupheadDir);
            Directory.CreateDirectory(pluginDir);

            // Remove files the previously installed release shipped but the new build no longer does.
            UpdateManifest? previous = ReadInstalledManifest(cupheadDir);
            if (previous != null)
            {
                foreach (UpdateFile old in previous.Files)
                {
                    if (!pluginFiles.ContainsKey(old.Name) && PluginUpdater.IsSafeFileName(old.Name))
                    {
                        string stale = Path.Combine(pluginDir, old.Name);
                        if (File.Exists(stale))
                        {
                            File.Delete(stale);
                        }
                    }
                }
            }

            // Write to temp files first so a failure never leaves a half-written DLL behind.
            foreach (KeyValuePair<string, byte[]> file in pluginFiles)
            {
                string target = Path.Combine(pluginDir, file.Key);
                string temp = target + ".tmp";
                File.WriteAllBytes(temp, file.Value);
                File.Move(temp, target, overwrite: true);
            }

            string installedManifestPath = Path.Combine(pluginDir, InstalledManifestFileName);
            if (manifest != null)
            {
                File.WriteAllText(installedManifestPath, PluginUpdater.SerializeManifest(manifest));
            }
            else if (File.Exists(installedManifestPath))
            {
                // Bundled build installed: the old release record no longer describes these files.
                File.Delete(installedManifestPath);
            }

            onProgress?.Invoke(100, manifest != null
                ? $"CoopHead {manifest.Version} installed successfully!"
                : "CoopHead installed successfully!");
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
            string pluginDir = GetPluginDirectory(cupheadDir);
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
