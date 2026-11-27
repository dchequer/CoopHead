using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CoopHead.Core.Installer;
using Microsoft.Win32;

namespace CoopHead.Installer
{
    public partial class MainWindow : Window
    {
        private bool _isBusy;

        public MainWindow()
        {
            InitializeComponent();
            Loaded += (_, __) => AutoDetectCuphead();
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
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
                    ? $"Installed (v{status.InstalledPluginVersion})"
                    : "Not Installed";
                ModStatusText.Foreground = (Brush)FindResource(status.IsCoopHeadInstalled ? "StatusGood" : "TextMuted");
            }

            InstallButton.Content = status.IsCoopHeadInstalled ? "Update / Reinstall" : "Install CoopHead";
            InstallButton.IsEnabled = !_isBusy && status.IsValidGameDirectory && !status.IsGameRunning;
            UninstallButton.IsEnabled = !_isBusy && status.IsValidGameDirectory && !status.IsGameRunning && (status.IsCoopHeadInstalled || status.IsBepInExInstalled);
            LaunchButton.IsEnabled = !_isBusy && status.IsValidGameDirectory;
        }

        private async void Install_Click(object sender, RoutedEventArgs e)
        {
            string dir = GamePathBox.Text.Trim();
            bool forceBep = ForceBepCheck.IsChecked == true;

            SetBusy(true, 5, "Preparing CoopHead payloads...");
            try
            {
                ModInstallerPayloads payloads = LoadEmbeddedPayloads();
                await Task.Run(() => ModInstaller.Install(
                    dir,
                    payloads,
                    forceBep,
                    (pct, msg) => Dispatcher.Invoke(() => SetProgress(pct, msg))));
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

        private void Launch_Click(object sender, RoutedEventArgs e)
        {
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
