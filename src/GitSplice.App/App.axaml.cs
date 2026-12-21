using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using GitSplice.App.Services;
using GitSplice.App.ViewModels;
using GitSplice.App.Views;

namespace GitSplice.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var settings = AppSettings.Load();
        UiScale.Value = settings.UiScale;
        UiScale.Changed += () => { settings.UiScale = UiScale.Value; settings.Save(); };
        RequestedThemeVariant = settings.DarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel(settings);
            // Never crash on an unexpected error in an event handler; report it instead.
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += async (_, e) =>
            {
                e.Handled = true;
                ErrorLog.Write("Unhandled UI exception", e.Exception);
                vm.StatusText = "Error: " + e.Exception.Message;
                if (vm.Owner != null)
                    await Dialogs.ShowMessageAsync(vm.Owner, "Unexpected error", e.Exception.ToString(), isError: true);
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                ErrorLog.Write("Unobserved task exception", e.Exception);
                e.SetObserved();
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                ErrorLog.Write("Fatal exception", e.ExceptionObject?.ToString() ?? "unknown");
            GitSplice.Core.GitRunner.CommandExecuted += result =>
            {
                if (!result.Success && !result.CommandLine.StartsWith("git credential"))
                    ErrorLog.Write($"git failed (exit {result.ExitCode}) in {result.WorkingDirectory}", $"$ {result.CommandLine}\n{result.Message}");
            };
            var window = new MainWindow { DataContext = vm };
            vm.Owner = window;
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => settings.Save();
            window.Opened += (_, _) => vm.ScheduleStartupUpdateCheck();

            var startPath = Program.StartupArgs.FirstOrDefault(Directory.Exists) ?? settings.LastRepository;
            if (!string.IsNullOrEmpty(startPath) && Directory.Exists(startPath))
                window.Opened += async (_, _) => await vm.OpenRepositoryAsync(startPath);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
