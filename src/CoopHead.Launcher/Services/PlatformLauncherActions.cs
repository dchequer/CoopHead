using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CoopHead.Core.Installer;

namespace CoopHead.Launcher.Services
{
    public enum LauncherAppearance
    {
        System,
        Dark,
        Light
    }

    public static class LauncherPreferences
    {
        private static string SelectionFilePath => Path.Combine(ReleaseChannel.DataDirectory, "selected-release.txt");
        private static string AppearanceFilePath => Path.Combine(ReleaseChannel.DataDirectory, "appearance.txt");
        private static string SavedDirFilePath => Path.Combine(ReleaseChannel.DataDirectory, "cuphead-dir.txt");

        public static string LoadSelectedReleaseTag()
        {
            try
            {
                if (!File.Exists(SelectionFilePath))
                {
                    return string.Empty;
                }
                string tag = File.ReadAllText(SelectionFilePath).Trim();
                return PluginUpdater.IsInstallableTag(tag, includeAlpha: true) ? tag : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static void SaveSelectedReleaseTag(string? tag)
        {
            try
            {
                Directory.CreateDirectory(ReleaseChannel.DataDirectory);
                if (string.IsNullOrWhiteSpace(tag))
                {
                    if (File.Exists(SelectionFilePath))
                    {
                        File.Delete(SelectionFilePath);
                    }
                }
                else
                {
                    File.WriteAllText(SelectionFilePath, tag.Trim());
                }
            }
            catch
            {
                // Best effort.
            }
        }

        public static LauncherAppearance LoadAppearance()
        {
            try
            {
                if (!File.Exists(AppearanceFilePath))
                {
                    return LauncherAppearance.System;
                }
                string raw = File.ReadAllText(AppearanceFilePath).Trim();
                return Enum.TryParse<LauncherAppearance>(raw, ignoreCase: true, out var parsed)
                    ? parsed
                    : LauncherAppearance.System;
            }
            catch
            {
                return LauncherAppearance.System;
            }
        }

        public static void SaveAppearance(LauncherAppearance appearance)
        {
            try
            {
                Directory.CreateDirectory(ReleaseChannel.DataDirectory);
                File.WriteAllText(AppearanceFilePath, appearance.ToString().ToLowerInvariant());
            }
            catch
            {
                // Best effort.
            }
        }

        public static string? LoadSavedCupheadDirectory()
        {
            try
            {
                if (!File.Exists(SavedDirFilePath))
                {
                    return null;
                }
                string path = File.ReadAllText(SavedDirFilePath).Trim();
                return string.IsNullOrWhiteSpace(path) ? null : path;
            }
            catch
            {
                return null;
            }
        }

        public static void SaveCupheadDirectory(string? path)
        {
            try
            {
                Directory.CreateDirectory(ReleaseChannel.DataDirectory);
                if (string.IsNullOrWhiteSpace(path))
                {
                    if (File.Exists(SavedDirFilePath))
                    {
                        File.Delete(SavedDirFilePath);
                    }
                }
                else
                {
                    File.WriteAllText(SavedDirFilePath, path.Trim());
                }
            }
            catch
            {
                // Best effort.
            }
        }

        public static void SetIncludeBetaAndSync(bool includeBeta, string? cupheadDir, IPlatformDriver driver)
        {
            ReleaseChannel.SetIncludeBeta(includeBeta);
            string? pluginDataDir = driver.ResolvePluginDataDirectory(cupheadDir);
            if (!string.IsNullOrWhiteSpace(pluginDataDir) &&
                !string.Equals(
                    Path.GetFullPath(pluginDataDir),
                    Path.GetFullPath(ReleaseChannel.DataDirectory),
                    StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Directory.CreateDirectory(pluginDataDir);
                    File.WriteAllText(
                        Path.Combine(pluginDataDir, "channel.txt"),
                        includeBeta ? ReleaseChannel.Beta : ReleaseChannel.Stable);
                }
                catch
                {
                    // Best effort for Proton prefix sync.
                }
            }
        }
    }

    public static class PlatformLauncherActions
    {
        public const string GitHubUrl = "https://github.com/dchequer/CoopHead";

        public static string GetCurrentLauncherVersion()
        {
            var info = typeof(PlatformLauncherActions).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            if (!string.IsNullOrWhiteSpace(info?.InformationalVersion))
            {
                return PluginUpdater.TrimBuildMetadata(info.InformationalVersion);
            }
            Version? v = typeof(PlatformLauncherActions).Assembly.GetName().Version;
            return v != null ? v.ToString(3) : "0.1.0";
        }

        public static string FormatDisplayPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return path;
            }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('/');
            if (string.IsNullOrEmpty(home))
            {
                return path;
            }
            if (string.Equals(path, home, StringComparison.Ordinal))
            {
                return "~";
            }
            if (path.StartsWith(home + "/", StringComparison.Ordinal))
            {
                return "~" + path.Substring(home.Length);
            }
            return path;
        }

        public static void WritePendingLobby(string lobby, string? cupheadDir, IPlatformDriver driver)
        {
            string? targetDir = driver.ResolvePluginDataDirectory(cupheadDir) ?? ReleaseChannel.DataDirectory;
            try
            {
                Directory.CreateDirectory(targetDir);
                File.WriteAllText(Path.Combine(targetDir, "pending-lobby.txt"), lobby);
            }
            catch
            {
                // Best effort.
            }
        }

        public static void LaunchCuphead(string cupheadDir, IPlatformDriver driver, string? lobbyToJoin = null)
        {
            if (driver.Platform == CupheadPlatform.MacOS)
            {
                EnsureSteamAppId(cupheadDir);
                string scriptPath = Path.Combine(cupheadDir, "run_bepinex.sh");
                if (!File.Exists(scriptPath))
                {
                    throw new FileNotFoundException("run_bepinex.sh is missing. Click Repair to reinstall BepInEx.", scriptPath);
                }
                StartBashScript(cupheadDir, scriptPath, Array.Empty<string>());
                return;
            }

            if (driver.Platform == CupheadPlatform.LinuxProton)
            {
                LauncherPreferences.SetIncludeBetaAndSync(ReleaseChannel.IncludeBeta(), cupheadDir, driver);
                if (!string.IsNullOrEmpty(lobbyToJoin))
                {
                    WritePendingLobby(lobbyToJoin, cupheadDir, driver);
                }
                OpenSteamGameLinux(SteamLibraryLocator.CupheadAppId, lobbyToJoin);
                return;
            }

            string url = string.IsNullOrEmpty(lobbyToJoin)
                ? "steam://rungameid/" + SteamLibraryLocator.CupheadAppId
                : "steam://run/" + SteamLibraryLocator.CupheadAppId + "//+connect_lobby%20" + Uri.EscapeDataString(lobbyToJoin);
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }

        public static void LaunchTwinTest(string cupheadDir, IPlatformDriver driver, bool swapRoles)
        {
            if (!driver.SupportsTwinTest)
            {
                throw new NotSupportedException("Twin Test is currently supported on Windows and macOS.");
            }

            string firstRole = swapRoles ? "guest" : "host";
            string secondRole = swapRoles ? "host" : "guest";

            if (driver.Platform == CupheadPlatform.MacOS)
            {
                EnsureSteamAppId(cupheadDir);
                string scriptPath = Path.Combine(cupheadDir, "run_bepinex.sh");
                if (!File.Exists(scriptPath))
                {
                    throw new FileNotFoundException("run_bepinex.sh is missing. Click Repair to reinstall BepInEx.", scriptPath);
                }
                StartBashScript(cupheadDir, scriptPath,
                    new[] { $"--coop-role={firstRole}", "--coop-input=gamepad", "--coop-host-port=27055", "--coop-guest-port=27056", "-screen-fullscreen", "0" });
                StartBashScript(cupheadDir, scriptPath,
                    new[] { $"--coop-role={secondRole}", "--coop-input=keyboard", "--coop-host-port=27055", "--coop-guest-port=27056", "-screen-fullscreen", "0" });
                return;
            }

            string exe = Path.Combine(cupheadDir, "Cuphead.exe");
            if (!File.Exists(exe))
            {
                throw new FileNotFoundException("Cuphead.exe was not found.", exe);
            }
            EnsureSteamAppId(cupheadDir);
            StartDirectExe(cupheadDir, exe,
                new[] { $"--coop-role={firstRole}", "--coop-input=gamepad", "--coop-host-port=27055", "--coop-guest-port=27056", "-screen-fullscreen", "0" });
            StartDirectExe(cupheadDir, exe,
                new[] { $"--coop-role={secondRole}", "--coop-input=keyboard", "--coop-host-port=27055", "--coop-guest-port=27056", "-screen-fullscreen", "0" });
        }

        public static void OpenUrl(string url)
        {
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = false });
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                {
                    Process.Start(new ProcessStartInfo("/usr/bin/open", url) { UseShellExecute = false });
                }
                else
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
            }
            catch
            {
                // Best effort.
            }
        }

        public static void OpenBepInExLog(string cupheadDir)
        {
            string logPath = ModInstaller.GetBepInExLogPath(cupheadDir);
            string target = File.Exists(logPath)
                ? logPath
                : Path.Combine(cupheadDir, "BepInEx");
            if (!File.Exists(target) && !Directory.Exists(target))
            {
                target = cupheadDir;
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                Process.Start(new ProcessStartInfo("/usr/bin/open", target) { UseShellExecute = false });
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                Process.Start(new ProcessStartInfo("xdg-open", target) { UseShellExecute = false });
            }
            else
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
        }

        public static string? GetRunningSelfBinaryPath(IPlatformDriver driver)
        {
            if (driver.Platform == CupheadPlatform.LinuxProton)
            {
                string? appImage = Environment.GetEnvironmentVariable("APPIMAGE");
                if (!string.IsNullOrWhiteSpace(appImage) && File.Exists(appImage))
                {
                    return appImage;
                }
            }
            return Environment.ProcessPath;
        }

        public static bool ApplySelfUpdateAndSpawnRestart(
            IPlatformDriver driver,
            byte[] downloadedBytes,
            string targetPath)
        {
            if (driver.Platform == CupheadPlatform.Windows)
            {
                string staged = targetPath + ".new";
                File.WriteAllBytes(staged, downloadedBytes);
                string script = Path.Combine(Path.GetTempPath(), "coophead-launcher-update.cmd");
                File.WriteAllText(script,
                    "@echo off\r\n" +
                    "ping 127.0.0.1 -n 3 > nul\r\n" +
                    $"move /y \"{staged}\" \"{targetPath}\" > nul\r\n" +
                    $"start \"\" \"{targetPath}\"\r\n" +
                    "del \"%~f0\"\r\n");
                Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + script + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                return true;
            }

            if (driver.Platform == CupheadPlatform.LinuxProton)
            {
                string staged = targetPath + ".new";
                File.WriteAllBytes(staged, downloadedBytes);
#pragma warning disable CA1416
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(
                        staged,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
#pragma warning restore CA1416
                string script = Path.Combine(Path.GetTempPath(), $"coophead-update-{Guid.NewGuid():N}.sh");
                File.WriteAllText(script,
                    "#!/bin/sh\n" +
                    "sleep 1\n" +
                    $"mv -f '{EscapeSingleQuotes(staged)}' '{EscapeSingleQuotes(targetPath)}'\n" +
                    $"'{EscapeSingleQuotes(targetPath)}' >/dev/null 2>&1 &\n" +
                    $"rm -f '{EscapeSingleQuotes(script)}'\n");
                Process.Start(new ProcessStartInfo("/bin/sh", script) { UseShellExecute = false, CreateNoWindow = true });
                return true;
            }

            if (driver.Platform == CupheadPlatform.MacOS)
            {
                // Resolve owning .app bundle (e.g. /Applications/CoopHead.app/Contents/MacOS/CoopHeadLauncher)
                string? appBundle = FindOwningAppBundle(targetPath);
                if (string.IsNullOrEmpty(appBundle) || appBundle.StartsWith("/Volumes/", StringComparison.OrdinalIgnoreCase))
                {
                    OpenUrl(PluginUpdater.DefaultReleasesBaseUrl + "/latest");
                    return false;
                }

                string stagingRoot = Path.Combine(Path.GetTempPath(), "coophead-mac-update-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stagingRoot);
                string zipPath = Path.Combine(stagingRoot, "CoopHead.app.zip");
                string extractedDir = Path.Combine(stagingRoot, "unpacked");
                Directory.CreateDirectory(extractedDir);
                File.WriteAllBytes(zipPath, downloadedBytes);

                using (var unzip = Process.Start(new ProcessStartInfo("/usr/bin/ditto")
                {
                    ArgumentList = { "-x", "-k", zipPath, extractedDir },
                    UseShellExecute = false,
                    CreateNoWindow = true
                }))
                {
                    unzip?.WaitForExit(30000);
                }

                string newApp = Path.Combine(extractedDir, "CoopHead.app");
                if (!Directory.Exists(newApp))
                {
                    throw new InvalidDataException("Downloaded CoopHead.app.zip did not contain CoopHead.app.");
                }

                string script = Path.Combine(stagingRoot, "swap.sh");
                File.WriteAllText(script,
                    "#!/bin/sh\n" +
                    "sleep 1\n" +
                    $"rm -rf '{EscapeSingleQuotes(appBundle)}'\n" +
                    $"mv '{EscapeSingleQuotes(newApp)}' '{EscapeSingleQuotes(appBundle)}'\n" +
                    $"/usr/bin/open -n '{EscapeSingleQuotes(appBundle)}'\n" +
                    $"rm -rf '{EscapeSingleQuotes(stagingRoot)}'\n");
                Process.Start(new ProcessStartInfo("/bin/sh", script) { UseShellExecute = false, CreateNoWindow = true });
                return true;
            }

            return false;
        }

        public static async Task<bool> ShouldOfferSelfUpdateAsync(
            PluginUpdater updater,
            IPlatformDriver driver,
            bool includePrereleases,
            CancellationToken ct = default)
        {
            PluginUpdater.InstallerAsset? latest = await updater
                .FetchLatestInstallerAsync(driver.LauncherAssetName, includePrereleases, ct)
                .ConfigureAwait(false);
            if (latest == null)
            {
                return false;
            }

            return await IsUpdateNeededForAssetAsync(driver, latest, ct).ConfigureAwait(false);
        }

        public static async Task<bool> IsUpdateNeededForAssetAsync(
            IPlatformDriver driver,
            PluginUpdater.InstallerAsset latest,
            CancellationToken ct = default)
        {
            if (driver.Platform == CupheadPlatform.MacOS)
            {
                string currentStr = GetCurrentLauncherVersion();
                if (Version.TryParse(PluginUpdater.TrimBuildMetadata(currentStr), out Version? currentVer) &&
                    PluginUpdater.TryParseLauncherReleaseVersion(latest.Tag, out Version? latestVer) &&
                    latestVer != null)
                {
                    return latestVer > currentVer;
                }
                return false;
            }

            string? selfPath = GetRunningSelfBinaryPath(driver);
            if (string.IsNullOrEmpty(selfPath) || !File.Exists(selfPath))
            {
                return false;
            }

            byte[] currentBytes = await File.ReadAllBytesAsync(selfPath, ct).ConfigureAwait(false);
            string currentSha = PluginUpdater.ComputeSha256(currentBytes);
            return !string.Equals(currentSha, latest.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        private static string? FindOwningAppBundle(string exePath)
        {
            DirectoryInfo? dir = new DirectoryInfo(Path.GetDirectoryName(exePath) ?? string.Empty);
            while (dir != null)
            {
                if (dir.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        private static string EscapeSingleQuotes(string value) => value.Replace("'", "'\\''");

        private static void EnsureSteamAppId(string cupheadDir)
        {
            string appIdPath = Path.Combine(cupheadDir, "steam_appid.txt");
            if (!File.Exists(appIdPath))
            {
                File.WriteAllText(appIdPath, SteamLibraryLocator.CupheadAppId);
            }
        }

        private static void StartBashScript(string workingDir, string scriptPath, IReadOnlyList<string> args)
        {
#pragma warning disable CA1416
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    scriptPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
#pragma warning restore CA1416

            var psi = new ProcessStartInfo("/bin/bash")
            {
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            psi.ArgumentList.Add(scriptPath);
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
            Process.Start(psi);
        }

        private static void StartDirectExe(string workingDir, string exePath, IReadOnlyList<string> args)
        {
            var psi = new ProcessStartInfo(exePath)
            {
                WorkingDirectory = workingDir,
                UseShellExecute = false
            };
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
            Process.Start(psi);
        }

        private static void OpenSteamGameLinux(string appId, string? lobbyToJoin)
        {
            string steamUri = string.IsNullOrEmpty(lobbyToJoin)
                ? $"steam://rungameid/{appId}"
                : $"steam://run/{appId}//+connect_lobby%20{Uri.EscapeDataString(lobbyToJoin)}";

            foreach (var (cmd, arg) in new[]
            {
                ("xdg-open", steamUri),
                ("steam", steamUri),
                ("flatpak", $"run com.valvesoftware.Steam {steamUri}")
            })
            {
                try
                {
                    var psi = new ProcessStartInfo(cmd) { UseShellExecute = false };
                    if (cmd == "flatpak")
                    {
                        psi.ArgumentList.Add("run");
                        psi.ArgumentList.Add("com.valvesoftware.Steam");
                        psi.ArgumentList.Add(steamUri);
                    }
                    else
                    {
                        psi.ArgumentList.Add(arg);
                    }
                    Process.Start(psi);
                    return;
                }
                catch
                {
                    // Try next launcher candidate.
                }
            }
            throw new InvalidOperationException("Could not open Steam (tried xdg-open, steam, and flatpak).");
        }
    }
}
