using System.IO.Compression;
using System.Text;
using CoopHead.Core.Installer;
using Xunit;

namespace CoopHead.Tests
{
    public class InstallerTests
    {
        [Fact]
        public void ParseLibraryFoldersVdf_ParsesModernAndLegacyPaths()
        {
            string vdf = @"
""libraryfolders""
{
	""0""
	{
		""path""		""C:\\Program Files (x86)\\Steam""
	}
	""1""
	{
		""path""		""D:\\Games\\SteamLibrary""
		""apps""
		{
			""268910""		""5792271770""
		}
	}
}";
            var paths = SteamLibraryLocator.ParseLibraryFoldersVdf(vdf);
            Assert.Equal(2, paths.Count);
            Assert.Equal(@"C:\Program Files (x86)\Steam", paths[0]);
            Assert.Equal(@"D:\Games\SteamLibrary", paths[1]);
        }

        [Fact]
        public void ModInstaller_InstallsPreservesConfigAndUninstallsCleanly()
        {
            string tempGameDir = Path.Combine(Path.GetTempPath(), "CoopHeadInstallerTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                // Arrange fake Cuphead directory
                Directory.CreateDirectory(Path.Combine(tempGameDir, "Cuphead_Data", "Managed"));
                File.WriteAllBytes(Path.Combine(tempGameDir, "Cuphead.exe"), new byte[] { 1, 2, 3 });
                File.WriteAllBytes(Path.Combine(tempGameDir, "Cuphead_Data", "Managed", "Assembly-CSharp.dll"), new byte[] { 4, 5, 6 });

                // Build minimal fake BepInEx zip in memory
                byte[] fakeBepZip;
                using (var ms = new MemoryStream())
                {
                    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        WriteEntry(zip, "winhttp.dll", "fake-winhttp");
                        WriteEntry(zip, "doorstop_config.ini", "enabled=true");
                        WriteEntry(zip, "BepInEx/core/BepInEx.dll", "fake-bepinex");
                        WriteEntry(zip, "BepInEx/config/BepInEx.cfg", "default-cfg");
                    }
                    fakeBepZip = ms.ToArray();
                }

                var payloads = new ModInstallerPayloads
                {
                    BepInExZipBytes = fakeBepZip,
                    CoopHeadPluginDllBytes = Encoding.UTF8.GetBytes("plugin-v1"),
                    CoopHeadCoreDllBytes = Encoding.UTF8.GetBytes("core-v1")
                };

                // Act 1: Fresh install
                ModInstaller.Install(tempGameDir, payloads, forceReinstallBepInEx: false, driver: PlatformDrivers.Windows);
                InstallStatus afterInstall = ModInstaller.Inspect(tempGameDir, PlatformDrivers.Windows);
                Assert.True(afterInstall.IsValidGameDirectory);
                Assert.True(afterInstall.IsBepInExInstalled);
                Assert.True(afterInstall.IsCoopHeadInstalled);

                // Customize config & reinstall -> custom config must survive
                string cfgPath = Path.Combine(tempGameDir, "BepInEx", "config", "BepInEx.cfg");
                File.WriteAllText(cfgPath, "user-custom-cfg");
                ModInstaller.Install(tempGameDir, payloads, forceReinstallBepInEx: true, driver: PlatformDrivers.Windows);
                Assert.Equal("user-custom-cfg", File.ReadAllText(cfgPath));

                // Act 2: Uninstall mod only
                ModInstaller.Uninstall(tempGameDir, removeBepInEx: false, driver: PlatformDrivers.Windows);
                InstallStatus afterModRemove = ModInstaller.Inspect(tempGameDir, PlatformDrivers.Windows);
                Assert.False(afterModRemove.IsCoopHeadInstalled);
                Assert.True(afterModRemove.IsBepInExInstalled);

                // Act 3: Full uninstall including BepInEx
                ModInstaller.Uninstall(tempGameDir, removeBepInEx: true, driver: PlatformDrivers.Windows);
                InstallStatus afterFullRemove = ModInstaller.Inspect(tempGameDir, PlatformDrivers.Windows);
                Assert.False(afterFullRemove.IsCoopHeadInstalled);
                Assert.False(afterFullRemove.IsBepInExInstalled);
                Assert.True(File.Exists(Path.Combine(tempGameDir, "Cuphead.exe")));
            }
            finally
            {
                if (Directory.Exists(tempGameDir))
                {
                    Directory.Delete(tempGameDir, recursive: true);
                }
            }
        }

        [Fact]
        public void ParseLibraryFoldersVdf_ParsesUnixLegacyAndModernPaths()
        {
            string vdf = @"
""libraryfolders""
{
	""0""
	{
		""path""		""/home/deck/.local/share/Steam""
	}
	""1""		""/run/media/mmcblk0p1/SteamLibrary""
}";
            var paths = SteamLibraryLocator.ParseLibraryFoldersVdf(vdf);
            Assert.Equal(2, paths.Count);
            Assert.Equal("/home/deck/.local/share/Steam", paths[0]);
            Assert.Equal("/run/media/mmcblk0p1/SteamLibrary", paths[1]);
        }

        [Fact]
        public void MacOSDriver_DiscoversLibrary_NormalizesAppSelection_PatchesRunScriptAndUninstalls()
        {
            string root = Path.Combine(Path.GetTempPath(), "CoopHeadMacTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                string steamRoot = Path.Combine(root, "Steam");
                string extLib = Path.Combine(root, "ExternalLib");
                string gameDir = Path.Combine(extLib, "steamapps", "common", "Cuphead Custom");
                string appBundle = Path.Combine(gameDir, "Cuphead.app");

                Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
                Directory.CreateDirectory(Path.Combine(extLib, "steamapps"));
                Directory.CreateDirectory(Path.Combine(appBundle, "Contents", "Resources", "Data", "Managed"));
                File.WriteAllBytes(Path.Combine(appBundle, "Contents", "Resources", "Data", "Managed", "Assembly-CSharp.dll"), new byte[] { 1, 2, 3 });

                File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"),
                    $"\"libraryfolders\" {{ \"0\" {{ \"path\" \"{extLib.Replace("\\", "\\\\")}\" }} }}");
                File.WriteAllText(Path.Combine(extLib, "steamapps", "appmanifest_268910.acf"),
                    "\"AppState\" { \"installdir\" \"Cuphead Custom\" }");

                IPlatformDriver driver = PlatformDrivers.MacOS;
                Assert.Equal(gameDir, driver.NormalizeSelection(appBundle));
                Assert.Equal(gameDir, SteamLibraryLocator.FindCupheadDirectory(driver, new[] { steamRoot }));

                byte[] fakeMacBepZip;
                using (var ms = new MemoryStream())
                {
                    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        WriteEntry(zip, "run_bepinex.sh", "#!/bin/sh\nexecutable_name=\"\"\n");
                        WriteEntry(zip, "libdoorstop.dylib", "fake-dylib");
                        WriteEntry(zip, "BepInEx/core/BepInEx.dll", "fake-bepinex");
                        WriteEntry(zip, "._run_bepinex.sh", "resource-fork-junk");
                    }
                    fakeMacBepZip = ms.ToArray();
                }

                var payloads = new ModInstallerPayloads
                {
                    BepInExZipBytes = fakeMacBepZip,
                    CoopHeadPluginDllBytes = Encoding.UTF8.GetBytes("mac-plugin"),
                    CoopHeadCoreDllBytes = Encoding.UTF8.GetBytes("mac-core")
                };

                ModInstaller.Install(gameDir, payloads, forceReinstallBepInEx: false, driver: driver);
                InstallStatus installed = ModInstaller.Inspect(gameDir, driver);
                Assert.True(installed.IsValidGameDirectory);
                Assert.True(installed.IsBepInExInstalled);
                Assert.True(installed.IsCoopHeadInstalled);
                Assert.Contains("executable_name=\"Cuphead.app\"", File.ReadAllText(Path.Combine(gameDir, "run_bepinex.sh")));
                Assert.False(File.Exists(Path.Combine(gameDir, "._run_bepinex.sh")));
                Assert.Equal($"\"{Path.Combine(gameDir, "run_bepinex.sh")}\" %command%", driver.GetSteamLaunchOption(gameDir));

                ModInstaller.Uninstall(gameDir, removeBepInEx: true, driver: driver);
                InstallStatus removed = ModInstaller.Inspect(gameDir, driver);
                Assert.False(removed.IsBepInExInstalled);
                Assert.False(removed.IsCoopHeadInstalled);
                Assert.True(Directory.Exists(appBundle));
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
        }

        [Fact]
        public void LinuxProtonDriver_ResolvesFlatpakRoots_Compatdata_AndInstallsWinBepInEx()
        {
            string root = Path.Combine(Path.GetTempPath(), "CoopHeadLinuxTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                string home = Path.Combine(root, "home");
                string flatpakSteam = Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam");
                string steamApps = Path.Combine(flatpakSteam, "steamapps");
                string gameDir = Path.Combine(steamApps, "common", "Cuphead");
                string pfxDir = Path.Combine(steamApps, "compatdata", "268910", "pfx");

                Directory.CreateDirectory(Path.Combine(gameDir, "Cuphead_Data", "Managed"));
                Directory.CreateDirectory(pfxDir);
                File.WriteAllBytes(Path.Combine(gameDir, "Cuphead.exe"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(gameDir, "Cuphead_Data", "Managed", "Assembly-CSharp.dll"), new byte[] { 2 });

                IPlatformDriver driver = PlatformDrivers.LinuxProton;
                Assert.Contains(Path.GetFullPath(flatpakSteam), driver.GetSteamRootCandidates(home));
                Assert.Equal(gameDir, SteamLibraryLocator.FindCupheadDirectory(driver, driver.GetSteamRootCandidates(home)));

                string? protonData = driver.ResolvePluginDataDirectory(gameDir);
                Assert.Equal(
                    Path.Combine(pfxDir, "drive_c", "users", "steamuser", "AppData", "Local", "CoopHead"),
                    protonData);
                Assert.Equal("WINEDLLOVERRIDES=\"winhttp=n,b\" %command%", driver.GetSteamLaunchOption(gameDir));
                Assert.False(driver.SupportsTwinTest);
                Assert.False(driver.SupportsDirectInGameLauncherHandoff);

                byte[] fakeWinZip;
                using (var ms = new MemoryStream())
                {
                    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        WriteEntry(zip, "winhttp.dll", "fake-winhttp");
                        WriteEntry(zip, "BepInEx/core/BepInEx.dll", "fake-bepinex");
                    }
                    fakeWinZip = ms.ToArray();
                }

                var payloads = new ModInstallerPayloads
                {
                    BepInExZipBytes = fakeWinZip,
                    CoopHeadPluginDllBytes = Encoding.UTF8.GetBytes("p1"),
                    CoopHeadCoreDllBytes = Encoding.UTF8.GetBytes("c1")
                };

                ModInstaller.Install(gameDir, payloads, forceReinstallBepInEx: false, driver: driver);
                InstallStatus status = ModInstaller.Inspect(gameDir, driver);
                Assert.True(status.IsBepInExInstalled);
                Assert.True(status.IsCoopHeadInstalled);
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
        }

        private static void WriteEntry(ZipArchive zip, string path, string content)
        {
            var entry = zip.CreateEntry(path);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
    }
}
