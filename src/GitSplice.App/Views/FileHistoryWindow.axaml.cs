using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using GitSplice.App.ViewModels;

namespace GitSplice.App.Views;

public partial class FileHistoryWindow : Window
{
    public FileHistoryWindow()
    {
        AvaloniaXamlLoader.Load(this);
        GitSplice.App.Services.UiScale.Attach(this);
        var blame = this.FindControl<ListBox>("BlameList")!;
        blame.DoubleTapped += (_, _) =>
        {
            if (DataContext is FileHistoryViewModel vm) vm.SelectCommitOfLine(blame.SelectedItem as BlameRowViewModel);
        };
    }
}
