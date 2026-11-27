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
                ModInstaller.Install(tempGameDir, payloads, forceReinstallBepInEx: false);
                InstallStatus afterInstall = ModInstaller.Inspect(tempGameDir);
                Assert.True(afterInstall.IsValidGameDirectory);
                Assert.True(afterInstall.IsBepInExInstalled);
                Assert.True(afterInstall.IsCoopHeadInstalled);

                // Customize config & reinstall -> custom config must survive
                string cfgPath = Path.Combine(tempGameDir, "BepInEx", "config", "BepInEx.cfg");
                File.WriteAllText(cfgPath, "user-custom-cfg");
                ModInstaller.Install(tempGameDir, payloads, forceReinstallBepInEx: true);
                Assert.Equal("user-custom-cfg", File.ReadAllText(cfgPath));

                // Act 2: Uninstall mod only
                ModInstaller.Uninstall(tempGameDir, removeBepInEx: false);
                InstallStatus afterModRemove = ModInstaller.Inspect(tempGameDir);
                Assert.False(afterModRemove.IsCoopHeadInstalled);
                Assert.True(afterModRemove.IsBepInExInstalled);

                // Act 3: Full uninstall including BepInEx
                ModInstaller.Uninstall(tempGameDir, removeBepInEx: true);
                InstallStatus afterFullRemove = ModInstaller.Inspect(tempGameDir);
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

        private static void WriteEntry(ZipArchive zip, string path, string content)
        {
            var entry = zip.CreateEntry(path);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
    }
}
