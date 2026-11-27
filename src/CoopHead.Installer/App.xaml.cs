using System;
using System.IO;
using System.Linq;
using System.Windows;
using CoopHead.Core.Installer;

namespace CoopHead.Installer
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            if (e.Args.Contains("--self-check", StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var win = new CoopHead.Installer.MainWindow();
                    win.ShowInTaskbar = false;
                    win.WindowState = WindowState.Minimized;
                    win.Opacity = 0;
                    win.Show();
                    win.UpdateLayout();

                    double barBottom = win.InstallProgressBar.TransformToAncestor(win).Transform(new Point(0, win.InstallProgressBar.ActualHeight)).Y;
                    double tipTop = win.TipText.TransformToAncestor(win).Transform(new Point(0, 0)).Y;
                    double btnBottom = win.InstallButton.TransformToAncestor(win).Transform(new Point(0, win.InstallButton.ActualHeight)).Y;
                    if (tipTop <= barBottom)
                    {
                        throw new InvalidOperationException($"Layout overlap detected: TipTop={tipTop:F1} <= BarBottom={barBottom:F1}");
                    }
                    if (btnBottom > win.ActualHeight)
                    {
                        throw new InvalidOperationException($"Layout clipped: BtnBottom={btnBottom:F1} > WinHeight={win.ActualHeight:F1}");
                    }

                    ModInstallerPayloads payloads = CoopHead.Installer.MainWindow.LoadEmbeddedPayloads();
                    string detected = SteamLibraryLocator.FindCupheadDirectory();
                    InstallStatus status = ModInstaller.Inspect(detected);

                    win.Close();
                    string summary = $"SELF-CHECK OK | Win={win.ActualWidth:F0}x{win.ActualHeight:F0} | BarBottom={barBottom:F1} TipTop={tipTop:F1} BtnBottom={btnBottom:F1} | Path={detected} | Valid={status.IsValidGameDirectory} | Bep={status.IsBepInExInstalled} | Mod={status.IsCoopHeadInstalled} ({status.InstalledPluginVersion}) | Zip={payloads.BepInExZipBytes.Length} | Plugin={payloads.CoopHeadPluginDllBytes.Length} | Core={payloads.CoopHeadCoreDllBytes.Length}";
                    Console.WriteLine(summary);
                    Shutdown(0);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("SELF-CHECK FAILED: " + ex);
                    Shutdown(1);
                }
                return;
            }

            var mainWindow = new CoopHead.Installer.MainWindow();
            MainWindow = mainWindow;
            mainWindow.Show();
        }
    }
}
