using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CoopHead.Launcher.Services;
using CoopHead.Launcher.ViewModels;
using CoopHead.Launcher.Views;

namespace CoopHead.Launcher
{
    public partial class MainWindow : Window
    {
        private static readonly Geometry CheckGeometry = Geometry.Parse("M 4,11 L 9,16 L 18,6");
        private static readonly Geometry DownloadGeometry = Geometry.Parse("M 11,3 L 11,15 M 6,10 L 11,15 L 16,10 M 4,19 L 18,19");
        private static readonly Geometry AlertGeometry = Geometry.Parse("M 11,4 L 11,13 M 11,17 L 11,17.2");
        private static readonly Geometry CrossGeometry = Geometry.Parse("M 5,5 L 17,17 M 17,5 L 5,17");
        private static readonly Geometry DotsGeometry = Geometry.Parse("M 5,11 L 5.2,11 M 11,11 L 11.2,11 M 17,11 L 17.2,11");

        private readonly LauncherViewModel _vm;

        public MainWindow()
            : this(new LauncherViewModel())
        {
        }

        public MainWindow(LauncherViewModel viewModel)
        {
            InitializeComponent();
            _vm = viewModel;
            DataContext = _vm;

            ConfigureWindowChrome();

            _vm.PropertyChanged += ViewModel_PropertyChanged;
            ActualThemeVariantChanged += (_, _) => ApplyBannerVisuals();
            _vm.AlertPrompt += (title, msg) => MessageDialog.ShowAlertAsync(this, title, msg);
            _vm.ConfirmPrompt += (title, msg) => MessageDialog.ShowConfirmAsync(this, title, msg);
            _vm.BrowseFolderPrompt += BrowseFolderAsync;
            _vm.CopyClipboard += CopyTextAsync;
            _vm.RequestClose += Close;

            ApplyBannerVisuals();
        }

        protected override async void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            await _vm.InitializeAsync(Program.AutoUpdateAndLaunch, Program.AutoLaunchLobby);
        }

        private void ConfigureWindowChrome()
        {
            if (_vm.IsMacOS)
            {
                ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.PreferSystemChrome;
                if (OuterBorder != null)
                {
                    OuterBorder.BorderThickness = new Thickness(0);
                }
            }
            else
            {
                ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
            }
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(LauncherViewModel.CurrentBannerKind))
            {
                if (Dispatcher.UIThread.CheckAccess())
                {
                    ApplyBannerVisuals();
                }
                else
                {
                    Dispatcher.UIThread.Post(ApplyBannerVisuals);
                }
            }
        }

        private void ApplyBannerVisuals()
        {
            (string startKey, string endKey, string borderKey, string badgeKey, Geometry icon) = _vm.CurrentBannerKind switch
            {
                BannerKind.Good => ("BannerGoodStartBrush", "BannerGoodEndBrush", "BannerGoodBorderBrush", "MugGreenBrush", CheckGeometry),
                BannerKind.Warn => ("BannerWarnStartBrush", "BannerWarnEndBrush", "BannerWarnBorderBrush", "MarqueeGoldAccentBrush", DownloadGeometry),
                BannerKind.Bad => ("BannerBadStartBrush", "BannerBadEndBrush", "BannerBadBorderBrush", "AlertCrimsonBrush", CrossGeometry),
                _ => ("BannerBusyStartBrush", "BannerBusyEndBrush", "BannerBusyBorderBrush", "InkMutedBrush", DotsGeometry)
            };

            if (StatusBanner != null)
            {
                IBrush? start = ResolveBrush(startKey);
                IBrush? end = ResolveBrush(endKey);
                if (start is ISolidColorBrush sBrush && end is ISolidColorBrush eBrush)
                {
                    StatusBanner.Background = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                        GradientStops =
                        {
                            new GradientStop(sBrush.Color, 0),
                            new GradientStop(eBrush.Color, 1)
                        }
                    };
                }
                StatusBanner.BorderBrush = ResolveBrush(borderKey);
            }

            if (StatusIconCircle != null)
            {
                StatusIconCircle.Fill = ResolveBrush(badgeKey);
            }

            if (StatusIconPath != null)
            {
                StatusIconPath.Data = icon;
            }
        }

        private IBrush? ResolveBrush(string resourceKey)
        {
            if (Application.Current != null &&
                Application.Current.TryGetResource(resourceKey, ActualThemeVariant, out object? value) &&
                value is IBrush brush)
            {
                return brush;
            }
            return null;
        }

        private async Task<string?> BrowseFolderAsync()
        {
            IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = _vm.IsMacOS
                    ? "Choose your Cuphead folder (or Cuphead.app)"
                    : "Choose your Cuphead installation folder",
                AllowMultiple = false
            });
            if (folders.Count > 0)
            {
                return folders[0].TryGetLocalPath();
            }
            return null;
        }

        private async Task CopyTextAsync(string text)
        {
            if (Clipboard != null)
            {
                await Clipboard.SetTextAsync(text);
            }
        }

        private void Titlebar_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);
            }
        }

        private void Minimize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Close_Click(object? sender, RoutedEventArgs e) => Close();
        private async void Browse_Click(object? sender, RoutedEventArgs e) => await _vm.BrowseCupheadAsync();
        private async void Primary_Click(object? sender, RoutedEventArgs e) => await _vm.ExecutePrimaryAsync();
        private async void UpdateNow_Click(object? sender, RoutedEventArgs e) => await _vm.UpdateNowAsync();
        private async void Repair_Click(object? sender, RoutedEventArgs e) => await _vm.InstallOrRepairAsync();
        private async void Uninstall_Click(object? sender, RoutedEventArgs e) => await _vm.UninstallAsync();
        private async void TwinTest_Click(object? sender, RoutedEventArgs e) => await _vm.LaunchTwinTestAsync();
        private async void RefreshUpdates_Click(object? sender, RoutedEventArgs e) => await _vm.CheckForUpdatesAsync(refreshVersions: true);
        private async void CopyLaunchOption_Click(object? sender, RoutedEventArgs e) => await _vm.CopySteamLaunchOptionAsync();
        private void OpenLogs_Click(object? sender, RoutedEventArgs e) => _vm.OpenLogs();
        private void GitHub_Click(object? sender, RoutedEventArgs e) => _vm.OpenGitHub();
        private void ToggleOptions_Click(object? sender, RoutedEventArgs e) => _vm.ShowOptions = !_vm.ShowOptions;
        private void SetAppearanceSystem_Click(object? sender, RoutedEventArgs e) => _vm.Appearance = LauncherAppearance.System;
        private void SetAppearanceDark_Click(object? sender, RoutedEventArgs e) => _vm.Appearance = LauncherAppearance.Dark;
        private void SetAppearanceLight_Click(object? sender, RoutedEventArgs e) => _vm.Appearance = LauncherAppearance.Light;
    }
}
