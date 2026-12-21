using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.App.Services;
using GitSplice.Core.Updates;

namespace GitSplice.App.ViewModels;

public sealed partial class MainViewModel
{
    private static readonly TimeSpan AutomaticCheckInterval = TimeSpan.FromHours(12);

    private ReleaseInfo? _availableRelease;
    private readonly InstallKind _installKind = UpdateService.DetectInstallKind();

    [ObservableProperty] private bool _isUpdateAvailable;
    [ObservableProperty] private string _updateText = "";
    [ObservableProperty] private bool _isInstallingUpdate;
    [ObservableProperty] private double _updateDownloadPercent;

    /// <summary>"Install" for installed copies, "Download" for a portable copy (opens the release page).</summary>
    public string UpdateButtonText => _installKind == InstallKind.Portable ? "Download…" : "Update now";

    /// <summary>Called once after the main window opens. Quiet: failures are only logged.</summary>
    public void ScheduleStartupUpdateCheck()
    {
        if (!_settings.CheckForUpdates) return;
        if (_settings.LastUpdateCheckUtc is { } lastCheck && DateTime.UtcNow - lastCheck < AutomaticCheckInterval) return;
        DispatcherTimer.RunOnce(async () => await CheckForUpdatesAsync(userAsked: false), TimeSpan.FromSeconds(4));
    }

    [RelayCommand]
    private Task CheckForUpdatesManuallyAsync() => CheckForUpdatesAsync(userAsked: true);

    private async Task CheckForUpdatesAsync(bool userAsked)
    {
        ReleaseInfo? release;
        try
        {
            release = await UpdateService.FindNewerReleaseAsync();
            _settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _settings.Save();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Update check failed", ex);
            if (userAsked) await ShowErrorAsync("Check for updates", ex);
            return;
        }

        var currentVersion = UpdateService.CurrentVersion.ToString(3);
        if (release == null)
        {
            if (userAsked && Owner != null)
                await Dialogs.ShowMessageAsync(Owner, "Check for updates", $"GitSplice {currentVersion} is the latest version.");
            return;
        }
        if (!userAsked && release.Version.ToString(3) == _settings.SkippedVersion) return;

        _availableRelease = release;
        UpdateText = $"GitSplice {release.Version.ToString(3)} is available (you have {currentVersion}).";
        IsUpdateAvailable = true;
    }

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        var release = _availableRelease;
        if (release == null) return;

        if (_installKind == InstallKind.Portable || release.WindowsSetup == null)
        {
            UpdateService.OpenInBrowser(release.PageUrl);
            return;
        }

        if (Owner != null)
        {
            var scopeNote = _installKind == InstallKind.AllUsers
                ? "\n\nGitSplice is installed for all users, so Windows will ask for administrator rights."
                : "";
            if (!await Dialogs.ConfirmAsync(Owner, "Update GitSplice",
                    $"Download and install GitSplice {release.Version.ToString(3)}?\nGitSplice will close and reopen when the update is installed.{scopeNote}",
                    "Update")) return;
        }

        try
        {
            IsInstallingUpdate = true;
            UpdateText = $"Downloading GitSplice {release.Version.ToString(3)}…";
            var progress = new Progress<double>(fraction =>
            {
                UpdateDownloadPercent = fraction * 100;
                UpdateText = $"Downloading GitSplice {release.Version.ToString(3)}… {fraction:P0}";
            });
            await UpdateService.StartInstallAsync(release, _installKind, progress);
            UpdateText = "Installing the update…";
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        }
        catch (Exception ex)
        {
            IsInstallingUpdate = false;
            UpdateText = $"GitSplice {release.Version.ToString(3)} is available.";
            await ShowErrorAsync("Update GitSplice", ex);
        }
    }

    [RelayCommand]
    private void ShowReleaseNotes()
    {
        if (_availableRelease != null) UpdateService.OpenInBrowser(_availableRelease.PageUrl);
    }

    [RelayCommand]
    private void SkipThisVersion()
    {
        if (_availableRelease != null)
        {
            _settings.SkippedVersion = _availableRelease.Version.ToString(3);
            _settings.Save();
        }
        IsUpdateAvailable = false;
    }

    [RelayCommand]
    private void RemindLater() => IsUpdateAvailable = false;
}
