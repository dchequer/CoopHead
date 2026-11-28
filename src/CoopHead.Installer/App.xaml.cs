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

                    double Top(FrameworkElement el) => el.TransformToAncestor(win).Transform(new Point(0, 0)).Y;
                    double Bottom(FrameworkElement el) => el.TransformToAncestor(win).Transform(new Point(0, el.ActualHeight)).Y;

                    double barBottom = Bottom(win.StatusBanner);
                    double tipTop = Top(win.FolderCard);
                    double btnBottom = Bottom(win.PrimaryButton);
                    double footerBottom = Bottom(win.Footer);
                    if (tipTop <= barBottom)
                    {
                        throw new InvalidOperationException($"Layout overlap: FolderCardTop={tipTop:F1} <= BannerBottom={barBottom:F1}");
                    }
                    if (Top(win.PrimaryButton) <= Bottom(win.HowToCard))
                    {
                        throw new InvalidOperationException("Layout overlap: launch button overlaps the how-to card");
                    }
                    if (Top(win.Footer) <= btnBottom || footerBottom > win.ActualHeight)
                    {
                        throw new InvalidOperationException($"Layout clipped: BtnBottom={btnBottom:F1} FooterBottom={footerBottom:F1} WinHeight={win.ActualHeight:F1}");
                    }
                    if (win.Icon == null)
                    {
                        throw new InvalidOperationException("Window icon (Assets/CoopHead.ico) failed to load");
                    }

                    // Resize/drag hit areas must line up with the visible card, not the shadow margin.
                    Rect card = win.Card.TransformToAncestor(win).TransformBounds(new Rect(win.Card.RenderSize));
                    var hitChecks = new (Point P, int Expected, string Name)[]
                    {
                        (new Point(card.Left + card.Width / 2, card.Top + card.Height / 2), CoopHead.Installer.MainWindow.HTCLIENT, "center"),
                        (new Point(card.Left + card.Width / 2, card.Bottom - 1), CoopHead.Installer.MainWindow.HTBOTTOM, "bottom edge"),
                        (new Point(card.Left + card.Width / 2, card.Bottom + 2), CoopHead.Installer.MainWindow.HTBOTTOM, "just below bottom edge"),
                        (new Point(card.Left + card.Width / 2, card.Bottom + 8), CoopHead.Installer.MainWindow.HTTRANSPARENT, "shadow below card"),
                        (new Point(card.Right - 1, card.Bottom - 1), CoopHead.Installer.MainWindow.HTBOTTOMRIGHT, "bottom-right corner"),
                        (new Point(card.Left + 1, card.Top + card.Height / 2), CoopHead.Installer.MainWindow.HTLEFT, "left edge"),
                        (new Point(card.Left + card.Width / 2, card.Top + 1), CoopHead.Installer.MainWindow.HTTOP, "top edge"),
                        (new Point(card.Left - 8, card.Top + card.Height / 2), CoopHead.Installer.MainWindow.HTTRANSPARENT, "shadow left of card"),
                    };
                    foreach (var (p, expected, name) in hitChecks)
                    {
                        int actual = win.HitTestCard(p, allowResize: true);
                        if (actual != expected)
                        {
                            throw new InvalidOperationException($"Hit-test mismatch at {name} ({p.X:F0},{p.Y:F0}): got {actual}, expected {expected}");
                        }
                    }

                    if (PluginUpdater.BepInExWinX64Sha256.Length != 64)
                    {
                        throw new InvalidOperationException($"Invalid BepInEx SHA-256 constant length: {PluginUpdater.BepInExWinX64Sha256.Length}");
                    }
                    string detected = SteamLibraryLocator.FindCupheadDirectory();
                    InstallStatus status = ModInstaller.Inspect(detected);

                    win.Close();
                    string summary = $"SELF-CHECK OK | Win={win.ActualWidth:F0}x{win.ActualHeight:F0} | BarBottom={barBottom:F1} TipTop={tipTop:F1} BtnBottom={btnBottom:F1} | Card={card.Left:F0},{card.Top:F0} {card.Width:F0}x{card.Height:F0} HitTest=OK | Path={detected} | Valid={status.IsValidGameDirectory} | Bep={status.IsBepInExInstalled} | Mod={status.IsCoopHeadInstalled} ({status.InstalledPluginVersion}) | BepSha={PluginUpdater.BepInExWinX64Sha256[..8]}";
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

            RecordLauncherPath();

            var mainWindow = new CoopHead.Installer.MainWindow();
            mainWindow.AutoUpdateAndLaunch = e.Args.Contains("--update-and-launch", StringComparer.OrdinalIgnoreCase);
            int lobbyIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--connect-lobby", StringComparison.OrdinalIgnoreCase));
            if (lobbyIndex >= 0 && lobbyIndex + 1 < e.Args.Length)
            {
                mainWindow.AutoLaunchLobby = e.Args[lobbyIndex + 1];
            }
            MainWindow = mainWindow;
            mainWindow.Show();
        }

        /// <summary>
        /// Lets the in-game update window find this launcher (%LOCALAPPDATA%\CoopHead\launcher-path.txt)
        /// to update and restart the game when Cuphead was started without it, e.g. from a Steam invite.
        /// </summary>
        private static void RecordLauncherPath()
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe))
                {
                    return;
                }
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CoopHead");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "launcher-path.txt"), exe);
            }
            catch
            {
                // Best effort: without it the game falls back to opening the download page.
            }
        }
    }
}
