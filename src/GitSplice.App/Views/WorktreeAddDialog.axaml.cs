using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using GitSplice.App.Services;
using GitSplice.App.ViewModels;

namespace GitSplice.App.Views;

public partial class WorktreeAddDialog : Window
{
    public WorktreeAddDialog()
    {
        AvaloniaXamlLoader.Load(this);
        GitSplice.App.Services.UiScale.Attach(this);
    }

    private WorktreeAddViewModel? Vm => DataContext as WorktreeAddViewModel;

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var folder = await Dialogs.PickFolderAsync(this, "Folder for the worktree");
        if (folder != null) Vm?.SetPathFromBrowse(folder);
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        if (Vm?.IsValid == true) Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
