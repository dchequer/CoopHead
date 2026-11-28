using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CoopHead.Core.Installer;
using Microsoft.Win32;

namespace CoopHead.Installer
{
    public partial class MainWindow : Window
    {
        private static readonly HttpClient Http = PluginUpdater.CreateDefaultHttpClient();
        private readonly PluginUpdater _updater = new PluginUpdater(Http);

        private bool _isBusy;
        private bool _isCheckingUpdates;
        private UpdateManifest? _latestRelease;
        private string? _updateCheckError;

        public MainWindow()
        {
            InitializeComponent();
            Loaded += async (_, __) =>
            {
                AutoDetectCuphead();
                await CheckForUpdatesAsync();
            };
        }

        /// <summary>Asks GitHub Releases for the newest published plugin build (no exe rebuild needed).</summary>
        private async Task<UpdateManifest?> CheckForUpdatesAsync()
        {
            _isCheckingUpdates = true;
            RefreshStatus();
            try
            {
                _latestRelease = await _updater.FetchLatestManifestAsync();
                _updateCheckError = null;
            }
            catch (Exception ex)
            {
                _latestRelease = null;
                _updateCheckError = ex.Message;
            }
            finally
            {
                _isCheckingUpdates = false;
                RefreshStatus();
            }
            return _latestRelease;
        }

        private bool IsUpdateAvailable(InstallStatus status)
        {
            if (_latestRelease == null || !status.IsCoopHeadInstalled)
            {
                return false;
            }
            try
            {
                return !PluginUpdater.IsInstalledUpToDate(GamePathBox.Text.Trim(), _latestRelease);
            }
            catch
            {
                return true;
            }
        }

        // Win32 hit-test codes (WM_NCHITTEST results).
        private const int WM_NCHITTEST = 0x0084;
        internal const int HTTRANSPARENT = -1;
        internal const int HTCLIENT = 1;
        internal const int HTLEFT = 10;
        internal const int HTRIGHT = 11;
        internal const int HTTOP = 12;
        internal const int HTTOPLEFT = 13;
        internal const int HTTOPRIGHT = 14;
        internal const int HTBOTTOM = 15;
        internal const int HTBOTTOMLEFT = 16;
        internal const int HTBOTTOMRIGHT = 17;

        /// <summary>Resize band around the visible card border, in DIPs: this much outside and inside it.</summary>
        private const double GripOutside = 4;
        private const double GripInside = 5;
        /// <summary>How far along each edge from a corner the diagonal (corner) resize applies.</summary>
        private const double CornerGrip = 16;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(WndProc);
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            // The launcher is a fixed card layout; Win+Up / Aero snap maximizing it only stretches the shadow.
            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_NCHITTEST)
            {
                return IntPtr.Zero;
            }
            long lp = lParam.ToInt64();
            var screen = new Point(unchecked((short)(lp & 0xFFFF)), unchecked((short)((lp >> 16) & 0xFFFF)));
            handled = true;
            return new IntPtr(HitTestCard(PointFromScreen(screen), WindowState == WindowState.Normal));
        }

        /// <summary>
        /// Maps a point (window DIPs) to a Win32 hit-test code using the visible card bounds, so the resize
        /// cursor appears on the border the user sees, not on the invisible shadow margin.
        /// </summary>
        internal int HitTestCard(Point p, bool allowResize)
        {
            Rect card = Card.TransformToAncestor(this).TransformBounds(new Rect(Card.RenderSize));
            Rect outer = card;
            outer.Inflate(GripOutside, GripOutside);
            if (!outer.Contains(p))
            {
                return HTTRANSPARENT;
            }
            if (!allowResize || ResizeMode != ResizeMode.CanResize)
            {
                return card.Contains(p) ? HTCLIENT : HTTRANSPARENT;
            }

            bool left = p.X < card.Left + GripInside;
            bool right = p.X > card.Right - GripInside;
            bool top = p.Y < card.Top + GripInside;
            bool bottom = p.Y > card.Bottom - GripInside;
            bool nearLeft = p.X < card.Left + CornerGrip;
            bool nearRight = p.X > card.Right - CornerGrip;
            bool nearTop = p.Y < card.Top + CornerGrip;
            bool nearBottom = p.Y > card.Bottom - CornerGrip;

            if ((top && nearLeft) || (left && nearTop)) return HTTOPLEFT;
            if ((top && nearRight) || (right && nearTop)) return HTTOPRIGHT;
            if ((bottom && nearLeft) || (left && nearBottom)) return HTBOTTOMLEFT;
            if ((bottom && nearRight) || (right && nearBottom)) return HTBOTTOMRIGHT;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
            if (top) return HTTOP;
            if (bottom) return HTBOTTOM;
            return HTCLIENT;
        }

        /// <summary>
        /// Drag the window from any empty spot of the card. Buttons, text boxes and checkboxes mark the
        /// click as handled, so it never reaches here for interactive controls.
        /// </summary>
        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private static string InstallerVersion =>
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

        /// <summary>Short, readable build label: "v0.1.3 · Nov 28, 2026" (date omitted when unknown).</summary>
        private static string FormatRelease(UpdateManifest m) =>
            "v" + PluginUpdater.FormatBuildLabel(m) +
            (m.PublishedUtc == default
                ? string.Empty
                : " · " + m.PublishedUtc.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture));

        private static string Describe(UpdateManifest m) =>
            $"Build {m.Version}" + (string.IsNullOrEmpty(m.Commit) ? string.Empty : $"\nCommit {m.Commit}") +
            (m.PublishedUtc == default ? string.Empty : $"\nPublished {m.PublishedUtc.ToLocalTime():g}");

        private void RefreshVersionBadge(InstallStatus status)
        {
            UpdateManifest? installed = status.IsCoopHeadInstalled ? status.InstalledManifest : null;
            if (installed != null)
            {
                VersionBadgeText.Text = "v" + PluginUpdater.FormatBuildLabel(installed);
                VersionBadge.ToolTip = "Installed CoopHead plugin\n" + Describe(installed) + "\n\nInstaller v" + InstallerVersion;
            }
            else if (status.IsCoopHeadInstalled)
            {
                VersionBadgeText.Text = "v" + PluginUpdater.TrimBuildMetadata(status.InstalledPluginVersion);
                VersionBadge.ToolTip = "Installed CoopHead plugin (bundled build)\nInstaller v" + InstallerVersion;
            }
            else
            {
                VersionBadgeText.Text = "v" + InstallerVersion;
                VersionBadge.ToolTip = "CoopHead installer v" + InstallerVersion + "\nThe plugin is not installed yet.";
            }
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void AutoDetectCuphead()
        {
            string detected = SteamLibraryLocator.FindCupheadDirectory();
            GamePathBox.Text = detected;
            RefreshStatus();
        }

        private void GamePathBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            RefreshStatus();
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Select Cuphead.exe inside your Cuphead folder",
                Filter = "Cuphead Executable (Cuphead.exe)|Cuphead.exe",
                FileName = "Cuphead.exe",
                CheckFileExists = true
            };

            if (Directory.Exists(GamePathBox.Text))
            {
                dialog.InitialDirectory = GamePathBox.Text;
            }

            if (dialog.ShowDialog(this) == true)
            {
                string? dir = Path.GetDirectoryName(dialog.FileName);
                if (!string.IsNullOrEmpty(dir))
                {
                    GamePathBox.Text = dir;
                    RefreshStatus();
                }
            }
        }

        private void RefreshStatus()
        {
            if (!IsLoaded)
            {
                return;
            }

            string dir = GamePathBox.Text.Trim();
            InstallStatus status = ModInstaller.Inspect(dir);

            if (!status.IsValidGameDirectory)
            {
                PathDot.Fill = (Brush)FindResource("StatusBad");
                PathValidationText.Text = string.IsNullOrEmpty(dir)
                    ? "Cuphead not auto-detected. Click Browse... to select Cuphead.exe."
                    : "Cuphead.exe / Assembly-CSharp.dll not found in this folder.";
                PathValidationText.Foreground = (Brush)FindResource("StatusBad");

                BepStatusText.Text = "—";
                BepStatusText.Foreground = (Brush)FindResource("TextMuted");
                ModStatusText.Text = "—";
                ModStatusText.Foreground = (Brush)FindResource("TextMuted");
            }
            else if (status.IsGameRunning)
            {
                PathDot.Fill = (Brush)FindResource("StatusWarn");
                PathValidationText.Text = "Cuphead is currently running — close the game before modifying files.";
                PathValidationText.Foreground = (Brush)FindResource("StatusWarn");
            }
            else
            {
                PathDot.Fill = (Brush)FindResource("StatusGood");
                PathValidationText.Text = "Valid Cuphead installation detected.";
                PathValidationText.Foreground = (Brush)FindResource("StatusGood");
            }

            if (status.IsValidGameDirectory)
            {
                BepStatusText.Text = status.IsBepInExInstalled ? "Installed" : "Will Install";
                BepStatusText.Foreground = (Brush)FindResource(status.IsBepInExInstalled ? "StatusGood" : "StatusWarn");

                ModStatusText.Text = status.IsCoopHeadInstalled
                    ? $"Installed (v{PluginUpdater.TrimBuildMetadata(status.InstalledPluginVersion)})"
                    : "Not Installed";
                ModStatusText.Foreground = (Brush)FindResource(status.IsCoopHeadInstalled ? "StatusGood" : "TextMuted");
                ModStatusText.ToolTip = status.InstalledManifest != null ? Describe(status.InstalledManifest) : null;
            }

            RefreshVersionBadge(status);

            bool updateAvailable = status.IsValidGameDirectory && IsUpdateAvailable(status);
            RefreshUpdateStatus(status, updateAvailable);

            if (!status.IsCoopHeadInstalled)
            {
                InstallButton.Content = "Install CoopHead";
            }
            else if (updateAvailable)
            {
                InstallButton.Content = "Update CoopHead";
            }
            else
            {
                InstallButton.Content = _latestRelease != null ? "Reinstall" : "Update / Reinstall";
            }
            InstallButton.IsEnabled = !_isBusy && status.IsValidGameDirectory && !status.IsGameRunning;
            UninstallButton.IsEnabled = !_isBusy && status.IsValidGameDirectory && !status.IsGameRunning && (status.IsCoopHeadInstalled || status.IsBepInExInstalled);
            LaunchButton.IsEnabled = !_isBusy && status.IsValidGameDirectory;
        }

        private void RefreshUpdateStatus(InstallStatus status, bool updateAvailable)
        {
            string brush;
            string text;
            object? tooltip = null;
            if (_isCheckingUpdates)
            {
                brush = "TextMuted";
                text = "Checking for updates...";
            }
            else if (_latestRelease == null)
            {
                brush = "StatusWarn";
                text = "Couldn't check for updates. The bundled build will be used.";
                tooltip = _updateCheckError;
            }
            else
            {
                string latest = FormatRelease(_latestRelease);
                tooltip = "Latest published build\n" + Describe(_latestRelease);
                if (!status.IsValidGameDirectory || !status.IsCoopHeadInstalled)
                {
                    brush = "TextMuted";
                    text = $"Latest build: {latest}. Downloaded on install.";
                }
                else if (updateAvailable)
                {
                    brush = "StatusWarn";
                    text = $"Update available: {latest}. Applied on Update or Launch.";
                }
                else
                {
                    brush = "StatusGood";
                    text = $"Up to date: {latest}.";
                }
            }

            UpdateDot.Fill = (Brush)FindResource(brush);
            UpdateStatusText.Foreground = (Brush)FindResource(brush);
            UpdateStatusText.Text = text;
            UpdateStatusText.ToolTip = tooltip;
        }

        /// <summary>
        /// Installs the newest published plugin build. Falls back to the build bundled inside this exe only
        /// when GitHub is unreachable AND CoopHead is not installed yet (never downgrades an existing install).
        /// </summary>
        private async Task InstallLatestAsync(string dir, bool forceBep)
        {
            Action<int, string> progress = (pct, msg) => Dispatcher.Invoke(() => SetProgress(pct, msg));
            ModInstallerPayloads bundled = LoadEmbeddedPayloads();

            SetProgress(5, "Checking GitHub for the latest CoopHead build...");
            UpdateManifest? manifest = await CheckForUpdatesAsync();

            if (manifest == null)
            {
                if (ModInstaller.Inspect(dir).IsCoopHeadInstalled)
                {
                    throw new InvalidOperationException(
                        "Could not reach GitHub to download the latest CoopHead build: " + _updateCheckError +
                        "\nYour current installation was left untouched.");
                }
                SetProgress(10, "GitHub unreachable, installing the bundled CoopHead build...");
                await Task.Run(() => ModInstaller.Install(dir, bundled, forceBep, progress));
                return;
            }

            int total = Math.Max(1, manifest.Files.Count);
            Dictionary<string, byte[]> files = await _updater.DownloadFilesAsync(
                manifest,
                // DownloadFilesAsync resumes on thread-pool threads (ConfigureAwait(false)), so marshal to the UI.
                (i, msg) => Dispatcher.Invoke(() => SetProgress(10 + (50 * i / total), msg)));

            await Task.Run(() => ModInstaller.Install(dir, bundled.BepInExZipBytes, files, manifest, forceBep, progress));
        }

        private async void Install_Click(object sender, RoutedEventArgs e)
        {
            string dir = GamePathBox.Text.Trim();
            bool forceBep = ForceBepCheck.IsChecked == true;

            SetBusy(true, 5, "Preparing CoopHead payloads...");
            try
            {
                await InstallLatestAsync(dir, forceBep);
            }
            catch (Exception ex)
            {
                SetProgress(0, "Install failed: " + ex.Message);
                MessageBox.Show(this, ex.Message, "CoopHead Installer", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false);
                RefreshStatus();
            }
        }

        private async void Uninstall_Click(object sender, RoutedEventArgs e)
        {
            string dir = GamePathBox.Text.Trim();
            bool removeBep = RemoveBepCheck.IsChecked == true;

            SetBusy(true, 10, "Uninstalling CoopHead...");
            try
            {
                await Task.Run(() => ModInstaller.Uninstall(
                    dir,
                    removeBep,
                    (pct, msg) => Dispatcher.Invoke(() => SetProgress(pct, msg))));
            }
            catch (Exception ex)
            {
                SetProgress(0, "Uninstall failed: " + ex.Message);
                MessageBox.Show(this, ex.Message, "CoopHead Installer", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false);
                RefreshStatus();
            }
        }

        private async void Launch_Click(object sender, RoutedEventArgs e)
        {
            string dir = GamePathBox.Text.Trim();
            InstallStatus status = ModInstaller.Inspect(dir);
            if (status.IsCoopHeadInstalled && !status.IsGameRunning)
            {
                SetBusy(true, 5, "Checking for CoopHead updates before launch...");
                try
                {
                    UpdateManifest? latest = await CheckForUpdatesAsync();
                    if (latest != null && !PluginUpdater.IsInstalledUpToDate(dir, latest))
                    {
                        await InstallLatestAsync(dir, forceBep: false);
                    }
                    else
                    {
                        SetProgress(100, latest != null ? "CoopHead is up to date. Launching..." : "Update check skipped (offline). Launching...");
                    }
                }
                catch (Exception ex)
                {
                    SetProgress(0, "Update failed: " + ex.Message);
                    MessageBoxResult choice = MessageBox.Show(this,
                        "Could not update CoopHead:\n" + ex.Message + "\n\nLaunch Cuphead with the currently installed version anyway?",
                        "CoopHead Installer", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (choice != MessageBoxResult.Yes)
                    {
                        return;
                    }
                }
                finally
                {
                    SetBusy(false);
                    RefreshStatus();
                }
            }

            try
            {
                Process.Start(new ProcessStartInfo("steam://rungameid/" + SteamLibraryLocator.CupheadAppId)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not launch Steam URI: " + ex.Message, "CoopHead Installer", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void SetBusy(bool busy, int progress = -1, string? status = null)
        {
            _isBusy = busy;
            GamePathBox.IsEnabled = !busy;
            ForceBepCheck.IsEnabled = !busy;
            RemoveBepCheck.IsEnabled = !busy;
            if (progress >= 0 && status != null)
            {
                SetProgress(progress, status);
            }
            RefreshStatus();
        }

        private void SetProgress(int percent, string message)
        {
            InstallProgressBar.Value = percent;
            ProgressStatusText.Text = message;
            ProgressStatusText.ToolTip = message; // long errors are trimmed with "..." in the single line
            ProgressPercentText.Text = percent > 0 ? percent + "%" : string.Empty;
        }

        internal static ModInstallerPayloads LoadEmbeddedPayloads()
        {
            return new ModInstallerPayloads
            {
                BepInExZipBytes = ReadResource("CoopHead.Installer.Payloads.BepInEx_win_x64_5.4.23.6.zip"),
                CoopHeadPluginDllBytes = ReadResource("CoopHead.Installer.Payloads.CoopHead.Plugin.dll"),
                CoopHeadCoreDllBytes = ReadResource("CoopHead.Installer.Payloads.CoopHead.Core.dll")
            };
        }

        private static byte[] ReadResource(string resourceName)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using Stream? stream = asm.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                throw new InvalidOperationException("Missing embedded resource: " + resourceName);
            }
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
    }
}
