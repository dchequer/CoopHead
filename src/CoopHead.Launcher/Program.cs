using System;
using System.IO;
using System.Linq;
using Avalonia;
using CoopHead.Core.Installer;

namespace CoopHead.Launcher
{
    internal static class Program
    {
        public static bool AutoUpdateAndLaunch { get; private set; }
        public static string? AutoLaunchLobby { get; private set; }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Contains("--self-check", StringComparer.OrdinalIgnoreCase))
            {
                return RunSelfCheck();
            }

            AutoUpdateAndLaunch = args.Contains("--update-and-launch", StringComparer.OrdinalIgnoreCase);
            int lobbyIndex = Array.FindIndex(args, a => string.Equals(a, "--connect-lobby", StringComparison.OrdinalIgnoreCase));
            if (lobbyIndex >= 0 && lobbyIndex + 1 < args.Length)
            {
                AutoLaunchLobby = args[lobbyIndex + 1];
            }

            RecordLauncherPath();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }

        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .LogToTrace();

        private static int RunSelfCheck()
        {
            try
            {
                IPlatformDriver driver = PlatformDrivers.Current;
                if (driver.BepInExSpec.ExpectedSha256.Length != 64)
                {
                    throw new InvalidOperationException($"Invalid BepInEx SHA-256 length: {driver.BepInExSpec.ExpectedSha256.Length}");
                }

                string detected = SteamLibraryLocator.FindCupheadDirectory(driver);
                InstallStatus status = ModInstaller.Inspect(detected, driver);

                string sampleJson = PluginUpdater.SerializeManifest(new UpdateManifest
                {
                    Version = "0.2.6",
                    Tag = "v0.2.6",
                    Files =
                    {
                        new UpdateFile { Name = "CoopHead.Plugin.dll", Sha256 = new string('a', 64), Size = 1 },
                        new UpdateFile { Name = "CoopHead.Core.dll", Sha256 = new string('b', 64), Size = 1 }
                    }
                });
                UpdateManifest parsed = PluginUpdater.ParseManifest(sampleJson);
                if (parsed.Tag != "v0.2.6")
                {
                    throw new InvalidOperationException("Manifest JSON roundtrip failed.");
                }

                // Initialize headless Avalonia app & ViewModel when display is not required (skip window Show on headless CI).
                var vm = new ViewModels.LauncherViewModel(driver);
                if (string.IsNullOrWhiteSpace(vm.PlatformLabel))
                {
                    throw new InvalidOperationException("PlatformLabel is empty.");
                }

                Console.WriteLine(
                    $"SELF-CHECK OK | Platform={driver.Platform} | Path={detected} | Valid={status.IsValidGameDirectory} | " +
                    $"Bep={status.IsBepInExInstalled} | Mod={status.IsCoopHeadInstalled} ({status.InstalledPluginVersion}) | " +
                    $"BepSha={driver.BepInExSpec.ExpectedSha256[..8]}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("SELF-CHECK FAILED: " + ex);
                return 1;
            }
        }

        private static void RecordLauncherPath()
        {
            IPlatformDriver driver = PlatformDrivers.Current;
            if (!driver.SupportsDirectInGameLauncherHandoff)
            {
                return;
            }

            try
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe))
                {
                    return;
                }
                string dir = ReleaseChannel.DataDirectory;
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "launcher-path.txt"), exe);
            }
            catch
            {
                // Best effort.
            }
        }
    }
}
