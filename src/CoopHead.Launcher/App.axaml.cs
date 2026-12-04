using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using CoopHead.Launcher.Services;
using CoopHead.Launcher.ViewModels;

namespace CoopHead.Launcher
{
    public sealed class App : Application
    {
        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var vm = new LauncherViewModel();
                ApplyAppearance(vm.Appearance);
                vm.AppearanceChanged += ApplyAppearance;

                var win = new MainWindow(vm);
                desktop.MainWindow = win;
            }

            base.OnFrameworkInitializationCompleted();
        }

        public void ApplyAppearance(LauncherAppearance appearance)
        {
            RequestedThemeVariant = appearance switch
            {
                LauncherAppearance.Dark => ThemeVariant.Dark,
                LauncherAppearance.Light => ThemeVariant.Light,
                _ => ThemeVariant.Default
            };
        }
    }
}
